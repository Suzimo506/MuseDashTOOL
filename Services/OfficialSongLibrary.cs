using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using AssetsTools.NET.Extra;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;
using MDEN.Protocol.Rules;

namespace MdModManager.Services;

// 官谱 UID -> 本地专辑配置 -> Addressables 依赖包 -> Texture2D。只读游戏目录。
internal sealed class OfficialSongLibrary
{
    internal sealed record Song(string Name, string Author, string[] Levels, string Cover);
    private static readonly Lock Gate = new();
    private static string? _gamePath;
    private static Task<OfficialSongLibrary>? _current;

    private readonly AssetsManager _assets = new();
    private readonly Dictionary<string, Song> _songs = new();
    private readonly Dictionary<string, string> _bundles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _heads = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Bitmap> _covers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _order = new();
    private readonly SemaphoreSlim _reader = new(1, 1);

    internal static Task<OfficialSongLibrary> OpenAsync(string? gamePath)
    {
        lock (Gate)
        {
            if (_current == null || !string.Equals(_gamePath, gamePath, StringComparison.OrdinalIgnoreCase))
            {
                _gamePath = gamePath;
                _current = Task.Run(() => new OfficialSongLibrary(gamePath));
            }
            return _current;
        }
    }

    private OfficialSongLibrary(string? gamePath)
    {
        if (string.IsNullOrWhiteSpace(gamePath)) return;
        try
        {
            var root = Path.Combine(gamePath, "MuseDash_Data", "StreamingAssets", "aa");
            var folder = Path.Combine(root, "StandaloneWindows64");
            if (!Directory.Exists(folder)) return;
            using var classes = typeof(OfficialSongLibrary).Assembly.GetManifestResourceStream("MdModManager.Assets.classdata.tpk");
            if (classes == null) return;
            _assets.LoadClassPackage(classes);
            var files = Directory.EnumerateFiles(folder, "*.bundle").ToDictionary(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase);
            foreach (var (file, path) in files)
            {
                const string headPrefix = "headimg_assets_";
                if (file.StartsWith(headPrefix + "head_", StringComparison.OrdinalIgnoreCase))
                    _heads[file[headPrefix.Length..file.LastIndexOf('_')]] = path;
                if (!file.StartsWith("config_others_assets_album", StringComparison.OrdinalIgnoreCase) ||
                    !char.IsAsciiDigit(file["config_others_assets_album".Length])) continue;
                try { ReadAlbum(path); }
                catch (Exception e) { RuntimeLog.Write("OfficialCover", $"跳过专辑 {file}：{e.GetType().Name}"); }
            }
            ReadCatalog(Path.Combine(root, "catalog.json"), files);
        }
        catch (Exception e) { RuntimeLog.Write("OfficialCover", $"读取本地曲库失败：{e.GetType().Name}"); }
    }

    internal Song? Find(string? uid)
    {
        if (string.IsNullOrEmpty(uid) || !ChartSelectionRules.IsRecommendableOfficialUid(uid)) return null;
        if (_songs.TryGetValue(uid, out var song)) return song;
        var variant = uid.IndexOf('_');
        return variant > 0 ? _songs.GetValueOrDefault(uid[..variant]) : null;
    }

    internal HashSet<(string Uid, int Difficulty)> OfficialDifficulties()
    {
        var result = new HashSet<(string, int)>();
        foreach (var (uid, song) in _songs)
        {
            if (!ChartSelectionRules.IsRecommendableOfficialUid(uid)) continue;
            // 隐藏谱和特殊谱的难度可能是符号或字母
            for (var i = 0; i < song.Levels.Length; ++i)
                if (song.Levels[i].Trim() is not ("" or "0")) result.Add((uid, i + 1));
        }
        return result;
    }

    private void ReadAlbum(string path)
    {
        var bundle = _assets.LoadBundleFile(path);
        try
        {
            var file = _assets.LoadAssetsFileFromBundle(bundle, 0, false);
            if (_assets.ClassDatabase == null)
                _assets.LoadClassDatabaseFromPackage(file.file.Metadata.UnityVersion);
            foreach (var asset in file.file.GetAssetsOfType(49)) // TextAsset
            {
                var json = _assets.GetBaseField(file, asset)["m_Script"].AsString;
                using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
                    { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                foreach (var row in doc.RootElement.EnumerateArray())
                {
                    string Field(string key) => row.TryGetProperty(key, out var value) ? value.ToString() : "";
                    var uid = Field("uid");
                    if (uid.Length != 0)
                        _songs[uid] = new Song(Field("name"), Field("author"),
                            Enumerable.Range(1, 5).Select(i => Field($"difficulty{i}")).ToArray(), Field("cover"));
                }
            }
        }
        finally { _assets.UnloadBundleFile(bundle); }
    }

    private void ReadCatalog(string path, Dictionary<string, string> files)
    {
        // 同一贴图可能被多首歌共用，资源包名也不一定等于曲名。
        using var stream = File.OpenRead(path);
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        var ids = root.GetProperty("m_InternalIds").EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
        var entries = root.GetProperty("m_EntryDataString").GetBytesFromBase64();
        var buckets = root.GetProperty("m_BucketDataString").GetBytesFromBase64();
        static int Int(byte[] data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4));
        // Addressables 紧凑目录每项有 7 个 Int32，第 1、3 项分别为资源路径和依赖桶索引。
        const int stride = 7 * sizeof(int);
        var count = Int(entries, 0);
        if (count < 0 || count != (entries.Length - 4) / stride) return;
        var bucketCount = Int(buckets, 0);
        if (bucketCount < 0 || bucketCount > (buckets.Length - 4) / 8) return;
        var offsets = new int[bucketCount];
        var pos = 4;
        for (var i = 0; i < bucketCount; i++)
        {
            var size = Int(buckets, pos + 4);
            if (size < 0 || size > (buckets.Length - pos - 8) / 4) return;
            offsets[i] = pos + 8;
            pos += 8 + size * 4;
        }
        for (var i = 0; i < count; i++)
        {
            var entry = 4 + stride * i;
            var id = ids[Int(entries, entry)];
            if (!id.Contains("/Stage/Cover/", StringComparison.OrdinalIgnoreCase)) continue;
            var dependency = Int(entries, entry + 8);
            if ((uint)dependency >= offsets.Length) continue;
            var offset = offsets[dependency];
            var size = Int(buckets, offset - 4);
            for (var j = 0; j < size; j++)
            {
                var index = Int(buckets, offset + j * 4);
                if ((uint)index >= count) continue;
                var name = Path.GetFileName(ids[Int(entries, 4 + stride * index)]);
                // 只允许已在本地目录枚举到的包，目录中的远程 URL 和绝对路径不参与文件读取。
                if (name.StartsWith("song_", StringComparison.OrdinalIgnoreCase) && files.TryGetValue(name, out var bundle))
                {
                    _bundles[Path.GetFileNameWithoutExtension(id)] = bundle;
                    break;
                }
            }
        }
    }

    internal async Task<Bitmap?> CoverAsync(string? uid, CancellationToken ct)
    {
        if (Find(uid) is not { Cover.Length: > 0 } song || !_bundles.TryGetValue(song.Cover, out var path)) return null;
        return await TextureAsync(path, song.Cover, ct).ConfigureAwait(false);
    }

    internal Task<Bitmap?> NativeAvatarAsync(int index, CancellationToken ct)
    {
        var name = $"head_{index}";
        return _heads.TryGetValue(name, out var path)
            ? TextureAsync(path, name, ct)
            : Task.FromResult<Bitmap?>(null);
    }

    private async Task<Bitmap?> TextureAsync(string path, string name, CancellationToken ct)
    {
        // AssetsManager 的流位置和缓存由单个读取任务持有。切换页面时丢弃尚未执行的请求。
        await _reader.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var key = path + "|" + name;
            if (_covers.TryGetValue(key, out var cached)) return cached;
            var bitmap = await Task.Run(() => Decode(path, name), ct).ConfigureAwait(false);
            if (bitmap == null) return null;
            // 仍在界面上显示的 Bitmap 由控件持有，淘汰时只移除缓存引用。
            if (_order.Count >= 96) _covers.Remove(_order.Dequeue());
            _covers[key] = bitmap;
            _order.Enqueue(key);
            return bitmap;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            RuntimeLog.Write("OfficialCover", $"读取贴图 {name} 失败：{e.GetType().Name}");
            return null;
        }
        finally { _reader.Release(); }
    }

    private Bitmap? Decode(string path, string cover)
    {
        var bundle = _assets.LoadBundleFile(path);
        try
        {
            var assets = _assets.LoadAssetsFileFromBundle(bundle, 0, false);
            foreach (var info in assets.file.GetAssetsOfType(28)) // Texture2D
            {
                var texture = _assets.GetBaseField(assets, info);
                if (!string.Equals(texture["m_Name"].AsString, cover, StringComparison.OrdinalIgnoreCase)) continue;
                int width = texture["m_Width"].AsInt, height = texture["m_Height"].AsInt;
                if (width is < 1 or > 4096 || height is < 1 or > 4096) return null;
                var format = texture["m_TextureFormat"].AsInt;
                var blocks = ((width + 3) / 4) * ((height + 3) / 4);
                int length = format switch { 4 => width * height * 4, 10 => blocks * 8, 12 => blocks * 16, _ => 0 };
                if (length == 0) return null;
                // 部分封面直接嵌在 Texture2D 中，其他封面引用同一包内的 .resS。
                var bytes = texture["image data"].AsByteArray;
                if (bytes is not { Length: > 0 })
                {
                    var data = texture["m_StreamData"];
                    var index = bundle.file.GetFileIndex(Path.GetFileName(data["path"].AsString));
                    if (index < 0 || data["size"].AsUInt < length) return null;
                    bundle.file.GetFileRange(index, out var start, out var size);
                    var offset = checked((long)data["offset"].AsULong);
                    if (offset > size - length) return null;
                    var reader = bundle.file.DataReader;
                    reader.Position = checked(start + offset);
                    bytes = reader.ReadBytes(length);
                }
                if (bytes.Length < length) return null;
                if (bytes.Length > length) bytes = bytes[..length]; // 只解码最高分辨率一层
                if (format == 4) return Thumbnail(bytes, width, height);
                var pixels = new BcDecoder().DecodeRaw(bytes, width, height, format == 10 ? CompressionFormat.Bc1 : CompressionFormat.Bc3);
                return Thumbnail(pixels, width, height);
            }
            return null;
        }
        finally { _assets.UnloadBundleFile(bundle); }
    }

    private static Bitmap Thumbnail<T>(T[] pixels, int width, int height) where T : unmanaged
    {
        // Unity 从左下角开始存储贴图。翻转行后按界面的高 DPI 显示尺寸缩小。
        var rgba = MemoryMarshal.AsBytes(pixels.AsSpan());
        var stride = width * 4;
        if (rgba.Length != stride * height) throw new InvalidDataException("封面像素数不符");
        var row = new byte[stride];
        for (int y = 0; y < height / 2; y++)
        {
            var top = rgba.Slice(y * stride, stride);
            var bottom = rgba.Slice((height - y - 1) * stride, stride);
            top.CopyTo(row);
            bottom.CopyTo(top);
            row.CopyTo(bottom);
        }
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            using var image = new Bitmap(PixelFormat.Rgba8888, AlphaFormat.Unpremul,
                handle.AddrOfPinnedObject(), new PixelSize(width, height), new Vector(96, 96), stride);
            var scale = Math.Min(1, 176d / Math.Max(width, height));
            return image.CreateScaledBitmap(new PixelSize(Math.Max(1, (int)Math.Round(width * scale)),
                Math.Max(1, (int)Math.Round(height * scale))), BitmapInterpolationMode.HighQuality);
        }
        finally { handle.Free(); }
    }
}
