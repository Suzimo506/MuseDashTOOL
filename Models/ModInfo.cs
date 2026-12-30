using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MdModManager.Models;

internal static class ModRepository
{
    public static string? Normalize(string? link)
    {
        if (link is null || link.Length > 200) return null;
        var match = Regex.Match(link.Trim(), @"\Ahttps://github\.com/([a-z0-9][a-z0-9-]{0,38})/([a-z0-9_.-]{1,104})/?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success || link.Any(c => !char.IsAscii(c))) return null;
        var repo = match.Groups[2].Value;
        if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) repo = repo[..^4];
        return repo.Length > 100 || repo.Trim('.').Length == 0 ? null : $"https://github.com/{match.Groups[1].Value}/{repo}";
    }
}

public sealed record ModHistoryPage(ModRelease[] Items, bool More);

public sealed record ModRelease(string Version, string Changes, bool Current, long? Published)
{
    public string DisplayVersion => string.IsNullOrWhiteSpace(Version) ? "—" : "v" + Version.TrimStart('v','V');
    public string Date => Published is long time
        ? DateTimeOffset.FromUnixTimeSeconds(time).ToLocalTime().ToString("yyyy-MM-dd") : "";
    public bool HasNotes => !string.IsNullOrWhiteSpace(Changes);
}

public class ModInfo
{
    public const string MirrorSource = "Mirror";
    // 字段名与 Gitee Mods.json 实际返回的小写 JSON key 精确匹配
    // AOT Source Generator 不支持 PropertyNameCaseInsensitive，必须逐字相同
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("version")]
    public string Version { get; set; } = "";

    [JsonPropertyName("author")]
    public string Author { get; set; } = "";
    public string? Uploader { get; set; }
    public string? UploaderProfile { get; set; }
    [JsonIgnore] public AvatarRef? UploaderPortrait { get; set; }

    [JsonPropertyName("fileName")]
    public string FileName { get; set; } = "";

    [JsonPropertyName("previousFiles")]
    public ModPredecessor[] PreviousFiles { get; set; } = [];

    // Gitee 没有 downloadLink 字段，通过 FileName 拼接，保留字段兼容老格式
    [JsonPropertyName("downloadLink")]
    public string DownloadLink { get; set; } = "";

    [JsonPropertyName("repository")]
    public string HomePage { get; set; } = "";

    [JsonPropertyName("description")]
    public string Description { get; set; } = "";

    [JsonPropertyName("configFile")]
    public string ConfigFile { get; set; } = "";

    // Gitee 用 "gameVersion" (string 而非 array), 为兼容两种格式保留 array 类型
    [JsonPropertyName("gameVersion")]
    public string GameVersion { get; set; } = "*";

    [JsonPropertyName("modDependencies")]
    public string[] DependentMods { get; set; } = [];

    [JsonPropertyName("libDependencies")]
    public string[] DependentLibs { get; set; } = [];

    [JsonPropertyName("incompatibleMods")]
    public string[] IncompatibleMods { get; set; } = [];

    [JsonPropertyName("sha256")]
    public string SHA256 { get; set; } = "";

    [JsonPropertyName("downloadCount")]
    public long? DownloadCount { get; set; }

    [JsonPropertyName("firstPublished")]
    public long? FirstPublished { get; set; }

    [JsonPropertyName("lastUpdated")]
    public long? LastUpdated { get; set; }

    [JsonPropertyName("uploadedAt")]
    public long UploadedAt { get; set; }

    [JsonPropertyName("deprecated")]
    public bool? Deprecated { get; set; }

    [JsonPropertyName("deprecationReason")]
    public string? DeprecationReason { get; set; }

    /// <summary>来源：Gitee / Mirror</summary>
    public string Source { get; set; } = "Gitee";
}

public class ModLinks
{
    [JsonPropertyName("Mods")]
    public ModInfo[] Mods { get; set; } = [];

    [JsonPropertyName("Count")]
    public int Count { get; set; }
}
