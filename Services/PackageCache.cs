using System.IO;
using System.Security.Cryptography;

namespace MdModManager.Services;

// Cache file contents only. Never persist a signed URL or use a cached file as an executable.
internal static class PackageCache
{
    private const int Budget = 128 * 1024 * 1024;
    private static string PathFor(string kind, string hash) =>
        Path.Combine(TimingZoneService.CacheDir, $"{kind}-{hash}.bin");

    internal static async Task<byte[]?> ReadAsync(string kind,string hash,long size,CancellationToken ct,string? local = null)
    {
        try
        {
            var file = new FileInfo(local ?? PathFor(kind,hash));
            if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                (local == null && file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(kind=="resume" ? -1 : -7)) ||
                (kind=="resume" ? file.Length < 65536 || file.Length >= size : file.Length != size)) return null;
            var bytes = await File.ReadAllBytesAsync(file.FullName,ct).ConfigureAwait(false);
            if (kind=="resume") return bytes.Length >= 65536 && bytes.Length < size ? bytes : null;
            return bytes.Length==size && Convert.ToHexStringLower(SHA256.HashData(bytes))==hash ? bytes : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static void Save(string kind,string hash,byte[] bytes)
    {
        if (bytes.Length > Budget || hash.Length!=64 || !hash.All(char.IsAsciiHexDigit)) return;
        lock (DiskCache.Location.Gate)
        {
            try
            {
                TimingZoneService.CacheWrite(PathFor(kind,hash),bytes);
                if (kind=="mod") RemovePartial(hash);
                long total = 0;
                int count = 0;
                var now = DateTime.UtcNow;
                foreach (var file in new DirectoryInfo(DiskCache.Local.Zone).EnumerateDirectories()
                    .Where(d => d.Name.Length==12 && d.Name.All(char.IsAsciiHexDigit) && !d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    .SelectMany(d => d.EnumerateFiles("*.bin"))
                    .Where(f => DiskCache.Identify(f,false)==CacheKind.Packages)
                    .OrderByDescending(f => f.LastWriteTimeUtc))
                {
                    var age = file.Name.StartsWith("resume-",StringComparison.Ordinal) ? 1 : 7;
                    if (file.LastWriteTimeUtc < now.AddDays(-age) || ++count>64 || (total+=file.Length)>Budget)
                        DiskCache.RemoveUnchanged(file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static void RemovePartial(string hash)
    {
        try { File.Delete(PathFor("resume",hash)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
