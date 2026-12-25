using MdModManager.Helpers;

namespace MdModManager.Services;

internal sealed record CustomChartEnvironment(string? LoaderVersion, bool HasCore, bool HasEntry,
    bool HasBetterMd, bool HasRuntime)
{
    // 已安装版本的兼容下限独立于新安装时提供的 MelonLoader 版本。
    public static readonly Version MinimumVersion = new(0, 7, 3);
    public bool VersionKnown => Version.TryParse(NumericVersion, out _);
    public string? NumericVersion => LoaderVersion?.Trim().TrimStart('v', 'V').Split('-', '+')[0];
    public bool VersionSupported => Version.TryParse(NumericVersion, out var version) && version >= MinimumVersion;
    public bool NeedsCore => !HasCore || !VersionSupported;
    public LoaderDependencies Dependencies { get; private init; } = new();
    public bool LoaderReady => !NeedsCore && HasEntry && Dependencies.Missing.Count == 0;
    public bool NeedsPackage => !LoaderReady || !HasBetterMd;
    public bool Ready => !NeedsPackage && HasRuntime;

    public static CustomChartEnvironment Inspect(string root)
    {
        var env = new CustomChartEnvironment(
            MelonLoaderService.ReadVersion(root),
            File.Exists(Path.Combine(root, "MelonLoader", "net6", "MelonLoader.dll")),
            new[] { "version.dll", "winhttp.dll", "winmm.dll" }.Any(name => File.Exists(Path.Combine(root, name))),
            File.Exists(Path.Combine(root, "Mods", "BetterMD.dll")),
            DotNetRuntimeHelper.IsDotNet6Installed());
        // 仅新装、升级或修复 0.7.5 时检查随包依赖，保留其他兼容版本的依赖。
        return env.NeedsCore || env.NumericVersion is "0.7.5" or "0.7.5.0"
            ? env with { Dependencies = LoaderDependencies.Inspect(root, env.NeedsCore) }
            : env;
    }
}
