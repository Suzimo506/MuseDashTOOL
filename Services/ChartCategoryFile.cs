#nullable enable
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SharedCharts;

// 两个客户端独立发布，共用同一份磁盘格式
internal sealed record ChartCategory
{
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    [JsonPropertyName("albums")] public string[] Albums { get; init; } = Array.Empty<string>();
    [JsonPropertyName("officialUids")] public string[] OfficialUids { get; init; } = Array.Empty<string>();
    [JsonPropertyName("cover")] public byte[]? Cover { get; init; }
}

internal sealed class ChartCategoryFile
{
    internal const int NameLimit = 20;
    internal const int CoverSize = 160;
    private readonly string _game;
    private readonly string _file;
    private (long Modified, long Length) _stamp;
    internal IReadOnlyList<ChartCategory> Items { get; private set; } = Array.Empty<ChartCategory>();
    internal bool Changed => Stamp() != _stamp;

    internal ChartCategoryFile(string game)
    {
        _game = Path.GetFullPath(game);
        _file = Path.Combine(_game, "UserData", "CustomAlbums", "categories.json");
        Load();
    }

    private (long, long) Stamp()
    {
        var info = new FileInfo(_file);
        return info.Exists ? (info.LastWriteTimeUtc.Ticks, info.Length) : (0L, 0L);
    }

    internal static bool IsCover(byte[]? bytes) =>
        bytes is { Length: >= 33 and <= 160000 } &&
        BinaryPrimitives.ReadUInt64BigEndian(bytes) == 0x89504E470D0A1A0A &&
        BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16)) == CoverSize &&
        BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20)) == CoverSize;

    internal static bool ValidName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= NameLimit && !name.Any(char.IsControl) &&
        name is not ("全部" or "全部自制谱" or "未分类" or "未分類" or "Root_Uncategorized" or "Uncategorized");

    private static readonly ConcurrentDictionary<string, (long Length, long Ticks, string Key)> AlbumKeys =
        new(StringComparer.OrdinalIgnoreCase);

    // 短哈希仅用于排除不可能命中的文件。写入分类时仍使用完整的 AlbumKey。
    internal static Func<string, string?, string?> CreateKeyResolver(IReadOnlyList<ChartCategory> groups)
    {
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        foreach (var key in group.Albums)
        {
            if (key.Length == 74 && key.StartsWith("album_cos-", StringComparison.OrdinalIgnoreCase) && key[10..].All(Uri.IsHexDigit))
                referenced.Add(key.Substring(10, 12));
            else
                referenced.Add(key);
        }
        return (file, cached) =>
        {
            if (referenced.Count == 0) return null;
            try { return ResolveKey(file, referenced, cached); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return "album_" + Path.GetFileNameWithoutExtension(file);
            }
        };
    }

    internal static string AlbumKey(string file) => ResolveKey(file, null, null)!;

    private static string? ResolveKey(string file, HashSet<string>? referenced, string? indexedKey)
    {
        var stem = Path.GetFileNameWithoutExtension(file);
        int pos = stem.LastIndexOf(" [", StringComparison.Ordinal);
        if (pos > 0 && stem.EndsWith(']'))
        {
            var hash = stem.Substring(pos + 2, stem.Length - pos - 3);
            if (hash.Length == 68 && hash.StartsWith("cos-", StringComparison.OrdinalIgnoreCase) && hash[4..].All(Uri.IsHexDigit))
                return "album_" + hash.ToLowerInvariant();
            if (hash.Length is >= 12 and <= 64 && hash.All(Uri.IsHexDigit))
            {
                if (referenced != null)
                {
                    if (!referenced.Contains(hash[..12]) && !referenced.Contains("album_" + stem)) return null;
                    if (indexedKey is { Length: 74 } && indexedKey.StartsWith("album_cos-" + hash, StringComparison.OrdinalIgnoreCase)
                        && indexedKey[10..].All(Uri.IsHexDigit)) return indexedKey;
                }
                var info = new FileInfo(file);
                long length = info.Length, ticks = info.LastWriteTimeUtc.Ticks;
                if (AlbumKeys.TryGetValue(info.FullName, out var cached) &&
                    cached.Length == length && cached.Ticks == ticks) return cached.Key;
                using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sha = SHA256.Create();
                var full = Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
                string key = full.StartsWith(hash, StringComparison.OrdinalIgnoreCase) ? "album_cos-" + full : "album_" + stem;
                AlbumKeys[info.FullName] = (length, ticks, key);
                return key;
            }
        }
        return "album_" + stem;
    }

    private sealed class Catalog
    {
        [JsonPropertyName("version")] public int Version { get; set; }
        [JsonPropertyName("groups")] public List<ChartCategory> Groups { get; set; } = new();
        [JsonPropertyName("importedFolders")] public List<string> ImportedFolders { get; set; } = new();
    }

    private List<string> _imported = new();

    internal void Load()
    {
        var stamp = Stamp();
        var catalog = new Catalog { Version = 2 };
        if (stamp.Item1 != 0)
        {
            using var stream = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                catalog.Groups = doc.RootElement.Deserialize<List<ChartCategory>>()!;
            else
            {
                if (!doc.RootElement.TryGetProperty("groups", out _)) throw new InvalidDataException();
                catalog = doc.RootElement.Deserialize<Catalog>()!;
            }
        }

        var groups = catalog.Groups;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (catalog.Version != 2 || groups == null || catalog.ImportedFolders == null ||
            groups.Any(c => string.IsNullOrWhiteSpace(c?.Name) || !names.Add(c.Name) ||
                c.Albums == null || c.Albums.Any(string.IsNullOrWhiteSpace) || c.Cover?.Length > 160000 ||
                c.OfficialUids == null || c.OfficialUids.Any(string.IsNullOrWhiteSpace)))
            throw new InvalidDataException("categories.json");

        // 老曲包仅导入一次，改名或删除分组后不让目录把它重新加回来
        var root = Path.Combine(_game, "Custom_Albums");
        var imported = new HashSet<string>(catalog.ImportedFolders, StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(root))
        {
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                var name = Path.GetFileName(dir);
                if (!File.Exists(Path.Combine(dir, "pack.json")) || !imported.Add(name)) continue;
                var members = Directory.EnumerateFiles(dir, "*.mdm").Select(AlbumKey);
                int i = groups.FindIndex(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (i >= 0)
                {
                    // 只跳过曲包中已导入的谱面，不能去掉用户显式添加的重复项。
                    var existing = groups[i].Albums;
                    groups[i] = groups[i] with { Albums = existing.Concat(members.Except(existing, StringComparer.OrdinalIgnoreCase)).ToArray() };
                }
                else
                {
                    if (name is "全部" or "Root_Uncategorized" or "未分类" or "Uncategorized" or "未分類" or "全部自制谱") name += " (pack)";
                    while (!names.Add(name)) name += " (pack)";
                    groups.Add(new ChartCategory { Name = name, Albums = members.ToArray() });
                }
            }
        }
        _stamp = stamp;
        _imported = imported.ToList();
        Items = groups;
    }

    internal void Save(List<ChartCategory> groups)
    {
        if (groups.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != groups.Count)
            throw new InvalidDataException("Duplicate category");
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        // 写入前检查版本，避免另一端正在编辑的分类被旧列表覆盖
        using var gate = new FileStream(_file + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None,
            1, FileOptions.DeleteOnClose);
        if (Changed) throw new InvalidOperationException("categories.json changed");
        var temp = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, new Catalog { Version = 2, Groups = groups, ImportedFolders = _imported });
            File.Move(temp, _file, true);
            Items = groups;
            _stamp = Stamp();
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
