using Avalonia.Media.Imaging;

namespace MdModManager.Services;

// Removing a reference must not dispose a bitmap that a visible control still holds.
internal sealed class ZoneBitmapCache(int maxItems, long maxBytes)
{
    private sealed record Entry(Bitmap Image, long Bytes, long Used);
    private readonly Dictionary<string, Entry> _items = new(StringComparer.Ordinal);
    private long _bytes, _clock;

    internal Bitmap? Find(string key)
    {
        lock (_items)
        {
            if (!_items.TryGetValue(key, out var entry)) return null;
            _items[key] = entry with { Used = ++_clock };
            return entry.Image;
        }
    }

    internal void Store(string key, Bitmap image)
    {
        long bytes = 4L * image.PixelSize.Width * image.PixelSize.Height;
        if (bytes > maxBytes) return;
        lock (_items)
        {
            if (_items.Remove(key, out var previous)) _bytes -= previous.Bytes;
            while (_items.Count >= maxItems || _bytes + bytes > maxBytes)
            {
                var oldest = _items.MinBy(p => p.Value.Used);
                _items.Remove(oldest.Key);
                _bytes -= oldest.Value.Bytes;
            }
            _items[key] = new(image, bytes, ++_clock);
            _bytes += bytes;
        }
    }

    internal Bitmap[] Snapshot(string prefix)
    {
        lock (_items)
            return _items.Where(p => p.Key.StartsWith(prefix, StringComparison.Ordinal))
                .Select(p => p.Value.Image).ToArray();
    }

    internal void Clear()
    {
        lock (_items) { _items.Clear(); _bytes = 0; }
    }
}

// Count all zone endpoints together. Only disposable cache files are eligible.
internal static class ZoneDiskBudget
{
    private const long MaxBytes = 96L * 1024 * 1024;
    private const int MaxFiles = 2048;
    private static readonly object Gate = new();
    private static long _bytes = MaxBytes;
    private static int _files = MaxFiles;
    private static bool _running;

    internal static void Check(long addedBytes = 0)
    {
        lock (Gate)
        {
            _bytes += addedBytes;
            if (addedBytes > 0) ++_files;
            if (_running || (_bytes < MaxBytes && _files < MaxFiles)) return;
            _running = true;
        }
        _ = Task.Run(Sweep);
    }

    private static void Sweep()
    {
        while (true)
        {
            lock (Gate) { _bytes = 0; _files = 0; }
            (long bytes, int files) usage;
            try { lock (DiskCache.Location.Gate) usage = Trim(DiskCache.Local.Zone); }
            catch (Exception)
            {
                lock (Gate) { _running = false; _bytes = MaxBytes; }
                return;
            }
            lock (Gate)
            {
                // Writes during the scan are counted conservatively. Leave headroom
                // after a trim so a long scroll does not start a scan per image.
                _bytes += usage.bytes;
                _files += usage.files;
                if (usage.files < MaxFiles && usage.bytes < MaxBytes &&
                    (_files >= MaxFiles || _bytes >= MaxBytes)) continue;
                _running = false;
                return;
            }
        }
    }

    internal static (long, int) Trim(string root)
    {
        if (!Directory.Exists(root)) return (0, 0);
        var entries = new List<FileInfo>();
        long total = 0;
        foreach (var folder in new DirectoryInfo(root).EnumerateDirectories())
        {
            if (folder.Name.Length != 12 || !folder.Name.All(char.IsAsciiHexDigit) ||
                folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            foreach (var file in folder.EnumerateFiles())
            {
                if (file.Attributes.HasFlag(FileAttributes.ReparsePoint) || DiskCache.Identify(file, false) == null) continue;
                if (file.Extension == ".tmp" && file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))
                {
                    try { file.Delete(); } catch (Exception) { }
                }
                if (file.Extension is not (".img" or ".gif" or ".jpg" or ".json" or ".preview")) continue;
                entries.Add(file);
                total += file.Length;
            }
        }
        int remaining = entries.Count;
        if (total >= MaxBytes || remaining >= MaxFiles)
        {
            foreach (var file in entries.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (total <= MaxBytes * 7 / 8 && remaining <= MaxFiles * 7 / 8) break;
                try
                {
                    var size = file.Length;
                    if (File.GetLastWriteTimeUtc(file.FullName) != file.LastWriteTimeUtc) continue;
                    file.Delete();
                    total -= size;
                    remaining--;
                }
                catch (Exception e) when (e is UnauthorizedAccessException or IOException) { }
            }
        }
        return (total, remaining);
    }
}
