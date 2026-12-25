using System.IO;
using System.Text.RegularExpressions;

namespace MdModManager.Services;

internal enum CacheKind { Covers, Motion, Packs, Avatars, Banners, Lists, Mdmc, Packages }

// Only recognize files produced by our cache writers. Never recursively delete a folder.
internal sealed class DiskCache(string root)
{
    internal static readonly CacheLocation Location = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MuseDashTOOL"));
    internal static DiskCache Local => Location.Current;
    internal string Root => root;
    internal string Zone => Path.Combine(root, "Zone-v1");
    internal string Mdmc => Path.Combine(root, "MdmcCovers");

    internal sealed record Usage(int Count, long Bytes);
    internal sealed record Report(Dictionary<CacheKind, Usage> Groups, bool Incomplete, long Removed);

    internal Report Scan()
    {
        var groups = Enum.GetValues<CacheKind>().ToDictionary(k => k, _ => new Usage(0, 0));
        var files = Files(out var incomplete);
        foreach (var (file, kind) in files)
        {
            var usage = groups[kind];
            groups[kind] = new(usage.Count + 1, usage.Bytes + file.Length);
        }
        return new(groups, incomplete, 0);
    }

    internal Report Clear(CacheKind? selected)
    {
        long removed = 0;
        var files = Files(out var incomplete);
        foreach (var (file, kind) in files)
        {
            if (selected != null && selected != kind) continue;
            var size = file.Length;
            if (RemoveUnchanged(file)) removed += size;
            else incomplete = true;
        }
        return new([], incomplete, removed);
    }

    internal static bool RemoveUnchanged(FileInfo file)
    {
        try
        {
            var now = new FileInfo(file.FullName);
            if (!now.Exists) return true;
            if (now.LastWriteTimeUtc != file.LastWriteTimeUtc || now.Length != file.Length ||
                now.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            now.Delete();
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return false; }
    }

    internal List<(FileInfo File, CacheKind Kind)> Files(out bool incomplete)
    {
        var files = new List<(FileInfo, CacheKind)>();
        bool failed = false;
        void Inspect(DirectoryInfo folder, bool mdmc)
        {
            try
            {
                if (!Accessible(folder)) return;
                foreach (var file in folder.EnumerateFiles())
                {
                    if (!file.Attributes.HasFlag(FileAttributes.ReparsePoint) && Identify(file, mdmc) is { } kind)
                        files.Add((file, kind));
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { failed = true; }
        }

        try
        {
            var parent = new DirectoryInfo(root);
            if (Accessible(parent.Parent!) && Accessible(parent))
            {
                Inspect(new(Mdmc), true);
                var zone = new DirectoryInfo(Zone);
                if (Accessible(zone))
                    foreach (var folder in zone.EnumerateDirectories())
                        if (folder.Name.Length == 12 && folder.Name.All(char.IsAsciiHexDigit))
                            Inspect(folder, false);
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { failed = true; }
        incomplete = failed;
        return files;
    }

    private static bool Accessible(DirectoryInfo folder)
    {
        try { return !File.GetAttributes(folder.FullName).HasFlag(FileAttributes.ReparsePoint); }
        catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { return false; }
    }

    internal static CacheKind? Identify(FileInfo file, bool mdmc)
    {
        var name = file.Name;
        // Interrupted writes use <target>.<guid>.tmp or .part. Leave active downloads alone.
        if (file.Extension == (mdmc ? ".part" : ".tmp"))
        {
            if (file.LastWriteTimeUtc > DateTime.UtcNow.AddHours(mdmc ? -1 : -24)) return null;
            var stem = Path.GetFileNameWithoutExtension(name);
            if (!Guid.TryParseExact(Path.GetExtension(stem).TrimStart('.'), "N", out _)) return null;
            name = Path.GetFileNameWithoutExtension(stem);
        }
        if (mdmc) return Regex.IsMatch(name, @"^[a-fA-F0-9]{64}\.gif$") ? CacheKind.Mdmc : null;
        return name switch
        {
            "zone.json" or "lobby.json" or "lobby-v2.json" or "explore-v2.json" => CacheKind.Lists,
            _ when Regex.IsMatch(name, @"^(mod|setup|resume)-[a-f0-9]{64}\.bin$") => CacheKind.Packages,
            _ when Regex.IsMatch(name, @"^v2-[a-fA-F0-9]{64}\.img$") => CacheKind.Covers,
            _ when Regex.IsMatch(name, @"^motion-[a-fA-F0-9]{64}\.gif$") => CacheKind.Motion,
            _ when Regex.IsMatch(name, @"^pack-[a-fA-F0-9]{64}\.img$") => CacheKind.Packs,
            _ when Regex.IsMatch(name, @"^(avatar_[a-fA-F0-9]{16}|rabbit_[a-fA-F0-9]{32})\.img$") => CacheKind.Avatars,
            _ when Regex.IsMatch(name, @"^(banner-[a-fA-F0-9]{32}\.jpg|owner-banner-[a-fA-F0-9]{32}\.preview)$") => CacheKind.Banners,
            _ when Regex.IsMatch(name, @"^(weekly-v[12]|picks-v[123]-[a-fA-F0-9]{64})\.json$") => CacheKind.Lists,
            _ => null
        };
    }
}
