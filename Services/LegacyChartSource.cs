using System.Security.Cryptography;
using System.Text;

namespace MdModManager.Services;

internal static class LegacyChartSource
{
    // 旧目录和程序集共用同一个标识。只匹配该标识，不把其他 *_Charts 目录当作迁移来源。
    public static bool Matches(string? name) => name is { Length: 7 } &&
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToUpperInvariant()))) ==
        "98356599667806A301D136523F8FDFFA7B696B7E79766511E81B36CB8AD3F7F6";

    public static bool MatchesMod(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var stem = name.Trim();
        if (stem.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)) stem = stem[..^9];
        if (stem.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) stem = stem[..^4];
        return Matches(stem);
    }

    public static string DisplayModName(string name) => MatchesMod(name) ? DisplayName : name;

    public static string? FindFolder(string gamePath)
    {
        const string suffix = "_Charts";
        if (string.IsNullOrWhiteSpace(gamePath) || !Directory.Exists(gamePath)) return null;
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        return Directory.EnumerateDirectories(gamePath, "*" + suffix, options)
            .FirstOrDefault(path => Matches(Path.GetFileName(path)[..^suffix.Length]));
    }

    public static string DisplayName => I18nService.Instance.CurrentLanguage == "en-US" ? "Legacy chart mod" : "旧版谱面模组";
}
