using MdModManager.Helpers;

namespace MdModManager.Services;

internal sealed record CustomChartEnvironment(string? LoaderVersion, bool HasCore, bool HasEntry,
    bool HasBetterMd, bool HasRuntime)
{
    // 与自制谱安装包中的 MelonLoader 对齐，不提示新版用户降级。
    public static readonly Version MinimumVersion = new(0, 7, 5);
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
        // A newer loader may use a different generator and different assets.
        return env.NeedsCore || env.NumericVersion is "0.7.5" or "0.7.5.0"
            ? env with { Dependencies = LoaderDependencies.Inspect(root, env.NeedsCore) }
            : env;
    }
}
