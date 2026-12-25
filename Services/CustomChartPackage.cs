using ICSharpCode.SharpZipLib.Zip;

namespace MdModManager.Services;

internal static class CustomChartPackage
{
    private const string Core = "MelonLoader/net6/MelonLoader.dll";
    private const string Mod = "Mods/BetterMD.dll";
    private const string Entry = "winhttp.dll";

    internal static IEnumerable<ClientFile> LoaderFiles(ClientRelease release, CustomChartEnvironment env)
    {
        if (env.LoaderReady) yield break;
        var full = release.Setup.Single(f => f.Kind=="melonloader");
        if (release.LoaderParts is not { Count:4 } parts || full.Version!="0.7.5")
        {
            yield return full;
            yield break;
        }
        if (env.NeedsCore) yield return parts["core"];
        if (!env.HasEntry || env.NeedsCore) yield return parts["entry"];
        if (env.Dependencies.Missing.Any(s => s!=LoaderDependencies.Unity)) yield return parts["cpp2il"];
        if (env.Dependencies.Missing.Contains(LoaderDependencies.Unity)) yield return parts["unity"];
    }

    internal static void Install(string archive, string gamePath, CustomChartEnvironment env, string kind, string expectedHash) =>
        Install([(archive,expectedHash)],gamePath,env,kind);

    internal static void Install(IReadOnlyList<(string Path,string Hash)> files, string gamePath, CustomChartEnvironment env, string kind)
    {
        var archives = new List<ZipFile>();
        try
        {
            foreach (var file in files)
            {
                var input = File.OpenRead(file.Path);
                try
                {
                    if (ClientRelease.Digest(input)!=file.Hash) throw new InvalidDataException("组件校验失败。");
                    input.Position = 0;
                    archives.Add(new ZipFile(input));
                }
                catch { input.Dispose(); throw; }
            }
            InstallVerified(archives,gamePath,env,kind);
        }
        finally { foreach (var archive in archives) archive.Close(); }
    }

    private static void InstallVerified(List<ZipFile> archives, string gamePath, CustomChartEnvironment env, string kind)
    {
        bool mod = kind == "bettermd" && !env.HasBetterMd;
        bool loader = kind == "melonloader" && !env.LoaderReady;
        if (!mod && !loader) return;
        var dependencies = env.Dependencies;
        if ((loader && env.NeedsCore && !Present(Core)) || (loader && (env.NeedsCore || !env.HasEntry) && !Present(Entry)) ||
            (loader && dependencies.Missing.Any(name => !Present(name))) ||
            (mod && !Present(Mod)) || archives.Any(zip => !zip.TestArchive(true)))
            throw new InvalidDataException("安装包缺少所需文件或校验失败，已停止安装。");

        bool Present(string name) => archives.Any(zip => zip.GetEntry(name) is { IsFile: true, Size: > 0 });
        var root = Path.GetFullPath(gamePath);
        // 升级时沿用原代理文件名，避免加载两份入口
        var entryName = new[] { Entry, "version.dll", "winmm.dll" }
            .FirstOrDefault(name => File.Exists(Path.Combine(root, name))) ?? Entry;
        var plan = new Dictionary<string, (ZipFile Archive, ZipEntry File, bool Replace)>(StringComparer.OrdinalIgnoreCase);
        ZipFile ReadUnity()
        {
            var zip = archives.Single(x => x.GetEntry(LoaderDependencies.Unity)!=null);
            var entry = zip.GetEntry(LoaderDependencies.Unity);
            if (entry.Size > 8388608) throw new InvalidDataException("Unity 依赖包大小异常。");
            using var stream = zip.GetInputStream(entry);
            var data = new byte[entry.Size];
            stream.ReadExactly(data);
            return new ZipFile(new MemoryStream(data));
        }
        using var unity = loader && dependencies.RestoreExtractedUnity ? ReadUnity() : null;
        if (unity != null)
        {
            if (!unity.TestArchive(true)) throw new InvalidDataException("Unity 依赖包校验失败。");
            foreach (ZipEntry file in unity)
            {
                if (!file.IsFile) continue;
                if (Path.GetFileName(file.Name) != file.Name || !file.Name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Unity 依赖文件名无效。");
                var name = LoaderDependencies.UnityFolder + file.Name;
                if (new FileInfo(Path.Combine(root,name)) is not { Exists:true, Length:>0 })
                    Add(name,unity,file,true);
            }
        }
        foreach (var zip in archives)
        foreach (ZipEntry file in zip)
        {
            if (!file.IsFile) continue;
            var name = file.Name.Replace('\\', '/');
            if (loader && LoaderDependencies.IsBundled(name))
            {
                if (dependencies.Missing.Contains(name) && !(name == LoaderDependencies.Unity && unity != null))
                    Add(name,zip,file,true);
            }
            else if (loader && name.Equals(Entry, StringComparison.OrdinalIgnoreCase))
            {
                if (env.NeedsCore || !env.HasEntry) Add(entryName,zip,file,env.NeedsCore);
            }
            else if (loader && env.NeedsCore && name.StartsWith("MelonLoader/", StringComparison.OrdinalIgnoreCase))
                Add(name,zip,file,true);
            else if (mod && name.Equals(Mod, StringComparison.OrdinalIgnoreCase))
                Add(name,zip,file,false);
        }

        void Add(string name, ZipFile source, ZipEntry file, bool replace)
        {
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
            if (!plan.TryAdd(path, (source,file,replace))) throw new InvalidDataException("安装包包含重复路径。");
        }

        // 只写本次需要的文件，保留现有模组、用户配置及其他插件。
        foreach (var (path, item) in plan.OrderBy(pair => pair.Value.File.Name == Entry))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var input = item.Archive.GetInputStream(item.File))
                using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    input.CopyTo(output);
                File.Move(pending, path, overwrite: item.Replace);
            }
            finally { File.Delete(pending); }
        }
        if (loader && dependencies.ResetLegacyPin) LoaderDependencies.ClearLegacyPin(root);
    }
}
