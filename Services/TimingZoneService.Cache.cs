using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Media.Imaging;
using MdModManager.Models;

namespace MdModManager.Services;

internal static partial class TimingZoneService
{
    // 合并公开目录的并发请求，单个页面退出不影响其他等待者
    private sealed class PublicCache<T>(TimeSpan lifetime)
    {
        private readonly object _gate = new();
        private Task<T>? _task;
        private long _expires;

        internal Task<T> GetAsync(Func<Task<T>> load, CancellationToken ct, bool refresh = false)
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_task == null || _task.IsCompleted &&
                    (refresh || !_task.IsCompletedSuccessfully || Environment.TickCount64 >= _expires))
                {
                    _expires = Environment.TickCount64 + (long)lifetime.TotalMilliseconds;
                    _task = load();
                }
                return _task.WaitAsync(ct);
            }
        }

        internal void Clear()
        {
            lock (_gate) _task = null;
        }
    }

    internal static async Task<Bitmap?> LoadAvatarAsync(AvatarRef avatar, CancellationToken ct)
    {
        if (avatar.Name is not { } name) return null;
        bool valid = avatar.Slot == 0
            ? name.Length == 39 && name.StartsWith("rabbit_", StringComparison.Ordinal)
            : name.Length == 23 && name.StartsWith("avatar_", StringComparison.Ordinal);
        if (!valid || !name[7..].All(char.IsAsciiHexDigit)) return null;
        // 头像名包含版本，换头像自动切换缓存
        var path = Path.Combine(CacheDir, name + ".img");
        static Bitmap Decode(byte[] bytes)
        {
            using var stream = new MemoryStream(bytes, false);
            return new Bitmap(stream);
        }
        try
        {
            if (new FileInfo(path) is { Exists: true, Length: > 0 and <= 49152 })
            {
                var saved = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
                return await Task.Run(() => Decode(saved), ct).ConfigureAwait(false);
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested) { }
        var data = await FetchAvatarAsync(avatar, name, ct).ConfigureAwait(false);
        if (data == null) return null;
        return await Task.Run(() =>
        {
            var image = Decode(data);
            ZoneImageLoader.SaveImage(path, data);
            return image;
        }, ct).ConfigureAwait(false);
    }

    internal static string CoverUrl(string id) => Api + "cover/" + id + "?v=2";
    internal static string CacheDir => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "MuseDashTOOL", "Cache", "Zone-v1",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Root)))[..12]);

    internal static void CacheWrite(string path, byte[] data)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(CacheDir);
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, path, true);
        }
        catch (Exception) { try { File.Delete(tmp); } catch (Exception) { } }
    }

    // Public preview data only. Recreate UI models on every read to isolate playback,
    // selection, local ownership and language changes across views.
    private sealed record Snapshot(byte[] Bytes, DateTime Time);
    private static readonly ConcurrentDictionary<bool, Snapshot> Previews = new();
    private static readonly ConcurrentDictionary<bool, Lazy<Task<Snapshot>>> Refreshes = new();

    private static ChartListing ParsePreview(bool lobby, byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        var data = doc.RootElement;
        if (lobby) return ParseLobby(data, "");
        var result = data.Deserialize<ChartPage>(JsonSerializerOptions.Web);
        if (result is not { Charts: not null, TotalPages: > 0 }) throw new InvalidDataException();
        return ParseZone(result, "");
    }

    internal static async Task<ChartListing> PreviewAsync(bool lobby, Action<ChartListing> show, CancellationToken ct)
    {
        string path = Path.Combine(CacheDir, lobby ? "lobby.json" : "zone.json");
        ChartListing? cached = null;
        try
        {
            if (!Previews.TryGetValue(lobby, out var snap))
            {
                var file = new FileInfo(path);
                if (file.Exists && file.Length <= 2097152)
                    snap = new(await File.ReadAllBytesAsync(path, ct), file.LastWriteTimeUtc);
            }
            if (snap != null && (DateTime.UtcNow - snap.Time).TotalHours is >= 0 and < 24)
            {
                cached = ParsePreview(lobby, snap.Bytes);
                Previews.TryAdd(lobby, snap);
                ct.ThrowIfCancellationRequested();
                show(cached);
                if (DateTime.UtcNow - snap.Time < TimeSpan.FromMinutes(2)) return cached;
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested) { cached = null; }

        async Task<Snapshot> Refresh()
        {
            try
            {
                var url = Api + "charts?" + (lobby ? "lobby=1" : "delivery=cdn-v1") + "&page=1&q=";
                var bytes = await Http.GetByteArrayAsync(url);
                if (bytes.Length > 2097152) throw new InvalidDataException();
                ParsePreview(lobby, bytes);
                var snapshot = Previews[lobby] = new(bytes, DateTime.UtcNow);
                await Task.Run(() => CacheWrite(path, bytes));
                return snapshot;
            }
            finally { Refreshes.TryRemove(lobby, out _); }
        }

        try
        {
            var fresh = await Refreshes.GetOrAdd(lobby, _ => new(Refresh)).Value.WaitAsync(ct);
            ct.ThrowIfCancellationRequested();
            var page = ParsePreview(lobby, fresh.Bytes);
            show(page);
            return page;
        }
        catch (Exception) when (cached != null && !ct.IsCancellationRequested) { return cached; }
    }
}

internal sealed class ZoneImageLoader : AsyncImageLoader.IAsyncImageLoader
{
    internal static readonly ZoneImageLoader Instance = new();
    private static readonly SemaphoreSlim Slots = new(4);
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1024 * 1024 };
    private readonly ConcurrentDictionary<string, Lazy<Task<Bitmap>>> _pending = new();
    private readonly Dictionary<string, Bitmap> _images = new();
    private static int _writes;

    public void Dispose() { lock (_images) _images.Clear(); }

    public async Task<Bitmap?> ProvideImageAsync(string url)
    {
        try { return await LoadAsync(url); }
        catch (Exception) { return null; }
    }

    private Task<Bitmap> LoadAsync(string url)
    {
        var uri = new Uri(url);
        var hash = Path.GetFileNameWithoutExtension(uri.AbsolutePath);
        if (hash.Length != 64 || !hash.All(char.IsAsciiHexDigit)) throw new InvalidDataException();
        bool art = uri.GetLeftPart(UriPartial.Path) == $"https://charts.jiazuidi.com/charts/pack-art/{hash}.jpg";
        if (!art && url != TimingZoneService.CoverUrl(hash)) throw new InvalidDataException();
        var key = (art ? "pack-" : "v2-") + hash;
        lock (_images) if (_images.TryGetValue(key, out var image)) return Task.FromResult(image);
        return _pending.GetOrAdd(key, _ => new(() => Task.Run(() => ReadAsync(key, uri, art ? hash : null)))).Value;
    }

    private async Task<Bitmap> ReadAsync(string key, Uri uri, string? hash)
    {
        Bitmap Decode(byte[] data)
        {
            if (hash != null && !Convert.ToHexString(SHA256.HashData(data)).Equals(hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            using var stream = new MemoryStream(data);
            return hash != null ? new Bitmap(stream) : Bitmap.DecodeToWidth(stream, 320);
        }
        await Slots.WaitAsync();
        try
        {
            string path = Path.Combine(TimingZoneService.CacheDir, key + ".img");
            Bitmap? bitmap = null;
            try
            {
                var file = new FileInfo(path);
                if (file.Exists && file.Length is > 0 and <= 1048576) bitmap = Decode(File.ReadAllBytes(path));
            }
            catch (Exception) { /* Repair truncated or invalid cache entries. */ }
            if (bitmap == null)
            {
                var data = hash != null ? await Client.GetByteArrayAsync(uri)
                    : await TimingZoneService.FetchCoverAsync(uri);
                bitmap = Decode(data);
                SaveImage(path, data);
            }
            lock (_images)
            {
                if (_images.Count >= 48) _images.Remove(_images.Keys.First());
                _images[key] = bitmap;
            }
            return bitmap;
        }
        finally
        {
            Slots.Release();
            _pending.TryRemove(key, out _);
        }
    }

    internal static void SaveImage(string path, byte[] data)
    {
        TimingZoneService.CacheWrite(path, data);
        if (Interlocked.Increment(ref _writes) % 32 != 1) return;
        try
        {
            long bytes = 0;
            foreach (var f in new DirectoryInfo(TimingZoneService.CacheDir).EnumerateFiles("*.img")
                         .OrderByDescending(f => f.LastWriteTimeUtc))
                if ((bytes += f.Length) > 96 * 1024 * 1024) f.Delete();
        }
        catch (Exception) { }
    }
}
