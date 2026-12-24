using System.IO;

namespace MdModManager.Services;

// A cache drive is local to this PC. Keep its pointer outside both the movable
// cache and the roaming account settings.
internal sealed class CacheLocation
{
    private const string FolderName = "MuseDashTOOL-Cache";
    private readonly string _pointer;
    private volatile DiskCache _current;
    internal DiskCache Current => _current;
    internal string DefaultRoot { get; }
    internal object Gate { get; } = new();

    internal CacheLocation(string home)
    {
        DefaultRoot = Path.Combine(home, "Cache");
        _pointer = Path.Combine(home, "cache-location.txt");
        _current = new(DefaultRoot);
        try
        {
            if (new FileInfo(_pointer) is not { Exists: true, Length: > 0 and < 32768 }) return;
            var path = File.ReadAllText(_pointer);
            if (Path.IsPathFullyQualified(path) && Same(Path.GetFileName(path), FolderName))
                _current = new(Path.GetFullPath(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    internal static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal string Destination(string selection)
    {
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selection));
        if (Same(folder, DefaultRoot) || Same(folder, Path.GetDirectoryName(DefaultRoot)!)) return DefaultRoot;
        return Same(Path.GetFileName(folder), FolderName) ? folder : Path.Combine(folder, FolderName);
    }

    private static void EnsureFolder(string path)
    {
        if (Directory.CreateDirectory(path).Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException();
    }

    // Serialize disk commits, not network requests. Copy first so a full drive,
    // file collision or failed preference write cannot strand the original cache.
    internal bool MoveTo(DiskCache source, string target)
    {
        lock (Gate)
        {
            if (source != Current || !Same(target, Destination(target)) ||
                target.StartsWith(source.Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                source.Root.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            if (Same(source.Root, target)) return true;
            var next = new DiskCache(target);
            var files = source.Files(out var incomplete);
            if (incomplete) throw new IOException(I18nService.Instance["Cache_Incomplete"]);
            EnsureFolder(Path.GetDirectoryName(target)!);
            EnsureFolder(target);
            EnsureFolder(next.Zone);
            EnsureFolder(next.Mdmc);
            var created = new List<FileInfo>();
            var temp = _pointer + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (new FileStream(Path.Combine(target, Path.GetRandomFileName()), FileMode.CreateNew,
                           FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (file, kind) in files)
                {
                    if (file.Extension is ".tmp" or ".part") continue;
                    var folder = kind == CacheKind.Mdmc ? next.Mdmc : Path.Combine(next.Zone, file.Directory!.Name);
                    if (folders.Add(folder)) EnsureFolder(folder);
                    var path = Path.Combine(folder, file.Name);
                    if (File.Exists(path)) throw new InvalidDataException();
                    File.Copy(file.FullName, path, overwrite: false);
                    var copy = new FileInfo(path);
                    created.Add(copy);
                    if (copy.Length != file.Length) throw new IOException(I18nService.Instance["Cache_Incomplete"]);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(_pointer)!);
                File.WriteAllText(temp, target);
                File.Move(temp, _pointer, true);
                _current = next;
            }
            catch
            {
                foreach (var file in created) DiskCache.RemoveUnchanged(file);
                try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                throw;
            }

            bool clean = true;
            foreach (var (file, _) in files) clean &= DiskCache.RemoveUnchanged(file);
            return clean;
        }
    }
}
