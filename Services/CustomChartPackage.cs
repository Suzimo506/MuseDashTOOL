using ICSharpCode.SharpZipLib.Zip;

namespace MdModManager.Services;

internal static class CustomChartPackage
{
    private const string Core = "MelonLoader/net6/MelonLoader.dll";
    private const string Mod = "Mods/BetterMD.dll";
    private const string Entry = "version.dll";

    internal static void Install(string archive, string gamePath, CustomChartEnvironment env)
    {
        if (!env.NeedsPackage) return;
        using var zip = new ZipFile(archive);
        var installEntry = !env.HasEntry || env.NeedsCore;
        if ((env.NeedsCore && !Present(Core)) || (installEntry && !Present(Entry)) ||
            (!env.HasBetterMd && !Present(Mod)) || !zip.TestArchive(true))
            throw new InvalidDataException("安装包缺少所需文件或校验失败，已停止安装。");

        bool Present(string name) => zip.GetEntry(name) is { IsFile: true, Size: > 0 };
        var root = Path.GetFullPath(gamePath);
        var entryName = new[] { "version.dll", "winhttp.dll", "winmm.dll" }
            .FirstOrDefault(name => File.Exists(Path.Combine(root, name))) ?? Entry;
        var plan = new Dictionary<string, ZipEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (ZipEntry file in zip)
        {
            if (!file.IsFile) continue;
            var name = file.Name.Replace('\\', '/');
            if (installEntry && name.Equals(Entry, StringComparison.OrdinalIgnoreCase))
                name = entryName;
            else if (!(env.NeedsCore && name.StartsWith("MelonLoader/", StringComparison.OrdinalIgnoreCase)) &&
                     !(!env.HasBetterMd && name.Equals(Mod, StringComparison.OrdinalIgnoreCase)))
                continue;

            var parts = name.Split('/');
            if (parts.Any(p => p is "" or "." or ".." || p.EndsWith('.') || p.EndsWith(' ') ||
                p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new InvalidDataException("安装包包含不安全的路径。");
            var path = root;
            foreach (var part in parts)
            {
                path = Path.Combine(path, part);
                if ((Directory.Exists(path) || File.Exists(path)) &&
                    File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("组件路径包含链接，已停止安装。");
            }
            if (!plan.TryAdd(path, file)) throw new InvalidDataException("安装包包含重复路径。");
        }

        // 只写本次需要的文件，保留现有模组、用户配置及其他插件。
        foreach (var (path, file) in plan.OrderBy(pair => pair.Value.Name == Entry))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var input = zip.GetInputStream(file))
                using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    input.CopyTo(output);
                File.Move(pending, path, overwrite: env.NeedsCore);
            }
            finally { File.Delete(pending); }
        }
    }
}
