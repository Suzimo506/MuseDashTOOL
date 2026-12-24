using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace MdModManager.Helpers;

internal static class MdmcGifCache
{
    private const int MaxFile = 64 * 1024 * 1024;
    private const long MaxCache = 192L * 1024 * 1024;
    private static string Folder => Services.DiskCache.Local.Mdmc;

    private static string PathFor(string url) => Path.Combine(Folder,
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url))) + ".gif");

    public static string? TryGet(string url)
    {
        var file = new FileInfo(PathFor(url));
        try
        {
            if (file.Exists && DateTime.UtcNow - file.LastWriteTimeUtc < TimeSpan.FromDays(1)
                && IsComplete(file.FullName)) return new Uri(file.FullName).AbsoluteUri;
        }
        catch (IOException) { }
        return null;
    }

    private static bool IsComplete(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is < 14 or > MaxFile) return false;
        Span<byte> header = stackalloc byte[10];
        stream.ReadExactly(header);
        if (!header.StartsWith("GIF89a"u8) && !header.StartsWith("GIF87a"u8)) return false;
        stream.Seek(-1, SeekOrigin.End);
        return stream.ReadByte() == 0x3B;
    }

    public static async Task<string> FetchAsync(HttpClient http, string url, CancellationToken ct)
    {
        var path = PathFor(url);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var part = path + "." + Guid.NewGuid().ToString("N") + ".part";
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, budget.Token)
                .ConfigureAwait(false);
            long? length = response.Content.Headers.ContentLength;
            if (response.StatusCode != HttpStatusCode.OK || length is < 14 or > MaxFile)
                throw new InvalidDataException();
            await using (var input = await response.Content.ReadAsStreamAsync(budget.Token).ConfigureAwait(false))
            await using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                var buffer = new byte[65536];
                int count;
                while ((count = await input.ReadAsync(buffer, budget.Token).ConfigureAwait(false)) != 0)
                {
                    if (output.Position + count > MaxFile) throw new InvalidDataException();
                    await output.WriteAsync(buffer.AsMemory(0, count), budget.Token).ConfigureAwait(false);
                }
                if (length.HasValue && length != output.Position) throw new InvalidDataException();
            }
            if (!IsComplete(part)) throw new InvalidDataException();
            lock (Services.DiskCache.Location.Gate)
            {
                path = PathFor(url);
                Directory.CreateDirectory(Folder);
                File.Move(part, path, true);
                Trim();
                return new Uri(path).AbsoluteUri;
            }
        }
        finally
        {
            try { File.Delete(part); } catch (IOException) { }
        }
    }

    private static void Trim()
    {
        try
        {
            long bytes = 0;
            foreach (var f in new DirectoryInfo(Folder).EnumerateFiles().OrderByDescending(f => f.LastWriteTimeUtc))
            {
                if (f.Attributes.HasFlag(FileAttributes.ReparsePoint) || Services.DiskCache.Identify(f, true) == null) continue;
                if (f.Extension == ".part" && DateTime.UtcNow - f.LastWriteTimeUtc > TimeSpan.FromHours(1)
                    || f.Extension == ".gif" && (bytes += f.Length) > MaxCache)
                {
                    try { f.Delete(); } catch (IOException) { }
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
