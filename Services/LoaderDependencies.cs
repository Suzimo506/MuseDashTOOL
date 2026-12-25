using System.Text.RegularExpressions;

namespace MdModManager.Services;

// Paths are the download cache used by MelonLoader 0.7.5's Il2CppAssemblyGenerator.
internal sealed class LoaderDependencies
{
    private const string Root = "MelonLoader/Dependencies/Il2CppAssemblyGenerator/";
    private const string LegacyVersion = "2022.1.0-pre-release.10";
    internal bool ResetLegacyPin { get; private set; }
    private const string Exe = Root + "Cpp2IL/Cpp2IL.exe";
    private const string PluginPath = "Plugins/Cpp2IL.Plugin.StrippedCodeRegSupport.dll";
    private const string Plugin = Root + "Cpp2IL/" + PluginPath;
    internal const string Unity = Root + "UnityDependencies_2019.4.41.zip";
    internal const string UnityFolder = Root + "UnityDependencies/";
    internal static bool IsBundled(string path) => path is Exe or Plugin or Unity;

    internal HashSet<string> Missing { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal bool RestoreExtractedUnity { get; private set; }

    internal static LoaderDependencies Inspect(string root, bool upgrade)
    {
        var result = new LoaderDependencies();
        long Size(string relative)
        {
            var file = new FileInfo(Path.Combine(root,relative));
            return file.Exists ? file.Length : 0;
        }
        string? Setting(string relative, string key)
        {
            var path = Path.Combine(root,relative);
            if (!File.Exists(path)) return null;
            foreach (var line in File.ReadLines(path))
            {
                var parts = line.Split('=',2);
                if (parts.Length == 2 && parts[0].Trim().Equals(key,StringComparison.OrdinalIgnoreCase))
                    return parts[1].Split('#',2)[0].Trim().Trim('"','\'');
            }
            return null;
        }

        const string config = Root + "Config.cfg";
        var forced = Setting("UserData/Loader.cfg","force_il2cpp_dumper_version");
        var unityVersion = Setting(config,"UnityVersion");
        result.ResetLegacyPin = forced == LegacyVersion;
        // Keep the standalone executable and its plugin together. The old framework
        // build cannot load the plugin and will replace the executable on startup.
        var pair = (Size(Exe), Size(Plugin));
        if (upgrade || result.ResetLegacyPin || pair is not ((14478147,10240) or (15137811,10752)))
        {
            result.Missing.Add(Exe);
            result.Missing.Add(Plugin);
        }
        // ML deletes the zip after extraction and only compares UnityVersion on later launches.
        // If that marker survived a partial deletion, it won't unpack a replacement zip.
        if (unityVersion == "2019.4.41")
        {
            if (Size(UnityFolder + "UnityEngine.CoreModule.dll") == 0)
            {
                result.RestoreExtractedUnity = true;
                result.Missing.Add(Unity);
            }
        }
        else if (Size(Unity) != 1343933 && (unityVersion is null or "" or "0.0.0.0" ||
            Size(UnityFolder + "UnityEngine.CoreModule.dll") == 0))
            result.Missing.Add(Unity);
        return result;
    }

    internal static void ClearLegacyPin(string root)
    {
        var cfg = Path.Combine(root,"UserData","Loader.cfg");
        if (!File.Exists(cfg)) return;
        if ((File.GetAttributes(Path.GetDirectoryName(cfg)!) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(cfg) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("配置路径包含链接，已停止修改。");
        var original = File.ReadAllText(cfg);
        var updated = Regex.Replace(original,
            """(?im)^([ \t]*force_il2cpp_dumper_version[ \t]*=[ \t]*)["']?2022\.1\.0-pre-release\.10["']?(?=[ \t]*(?:#|\r?$))""",
            "$1\"\"");
        if (updated == original) return;
        var temp = cfg + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp,updated);
            File.Replace(temp,cfg,temp + ".bak");
        }
        finally { File.Delete(temp); }
    }
}
