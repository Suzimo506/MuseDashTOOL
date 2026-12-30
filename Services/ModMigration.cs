using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using MdModManager.Models;

namespace MdModManager.Services;

// Only names and digests from approved releases can identify a renamed installation.
internal static class ModMigration
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private const string Disabled = ".disabled";

    internal static string DllName(string path) => Path.GetFileName(
        path.EndsWith(Disabled, StringComparison.OrdinalIgnoreCase) ? path[..^Disabled.Length] : path);

    private static string Digest(string path)
    {
        var file = new FileInfo(path);
        if ((file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length is <= 0 or > 33554432)
            return "";
        using var input = file.OpenRead();
        return Convert.ToHexStringLower(SHA256.HashData(input));
    }

    internal static bool Matches(string path, string filename, string sha, ModPredecessor[] history)
    {
        var name = DllName(path);
        if (!Names.Equals(name, filename) && !history.Any(h => Names.Equals(name, h.FileName))) return false;
        try
        {
            var actual = Digest(path);
            return actual.Length == 64 && (Names.Equals(actual, sha) || history.Any(h => Names.Equals(actual, h.Sha256)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static async Task<long?> InstallAsync(HttpClient client, string reference, string gamePath,
        string filename, string sha, ModPredecessor[] history, string? updating, CancellationToken ct = default)
    {
        var folder = Path.GetFullPath(Path.Combine(gamePath, "Mods"));
        Directory.CreateDirectory(folder);
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        var temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            if (GameRunning()) throw new IOException(I18nService.Instance["Mod_RenameClose"]);
            var count = await ModDelivery.InstallAsync(client, reference, temp, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            Commit(folder, filename, sha, history, updating, temp, GameRunning());
            return count;
        }
        finally
        {
            Gate.Release();
            try { File.Delete(temp); } catch (IOException) { }
        }
    }

    private static bool GameRunning()
    {
        var games = Process.GetProcessesByName("MuseDash");
        foreach (var game in games) game.Dispose();
        return games.Length != 0;
    }

    internal static void Commit(string folder, string filename, string sha, ModPredecessor[] history,
        string? updating, string temp, bool gameRunning)
    {
        if (filename != Path.GetFileName(filename) || !filename.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            || filename.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || sha.Length != 64 || !Names.Equals(Digest(temp), sha))
            throw new InvalidDataException(I18nService.Instance["Mods_FileHash"]);

        var paths = history.Select(h => h.FileName).Append(filename).Distinct(Names)
            .SelectMany(n => new[] { n, n + Disabled }).ToArray();
        if (paths.Any(n => Path.GetFileName(n) != n || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidDataException(I18nService.Instance["Mods_InvalidDownload"]);
        var existing = paths.Select(n => Path.Combine(folder, n)).Where(File.Exists).ToArray();
        var conflict = new IOException(I18nService.Instance["Mod_RenameConflict"]);
        if (existing.Length > 1 || (updating != null && (existing.Length != 1 ||
            !Names.Equals(Path.GetFullPath(updating), existing[0])))) throw conflict;
        var old = existing.SingleOrDefault();
        var target = Path.Combine(folder, filename);
        if (old != null)
        {
            var actual = Digest(old);
            if (Names.Equals(actual, sha)) return; // A name-only approval never migrates files.
            if (updating == null || actual.Length != 64 || !history.Any(h => Names.Equals(actual, h.Sha256)))
                throw conflict;
            if (old.EndsWith(Disabled, StringComparison.OrdinalIgnoreCase)) target += Disabled;
        }

        var staging = Path.Combine(Path.GetDirectoryName(folder)!, "Mods_Staging");
        if (paths.Any(n => File.Exists(Path.Combine(staging, n))) || gameRunning)
            throw new IOException(I18nService.Instance["Mod_RenameClose"]);
        if (old == null || Names.Equals(old, target))
        {
            File.Move(temp, target, overwrite: old != null);
            return;
        }

        // Commit the verified file without overwriting an unrelated destination. Roll back
        // the new copy if the old file changed or cannot be removed.
        File.Move(temp, target);
        try
        {
            var actual = Digest(old);
            if (actual.Length != 64 || !history.Any(h => Names.Equals(actual, h.Sha256))) throw conflict;
            File.Delete(old);
        }
        catch
        {
            if (Names.Equals(Digest(target), sha)) File.Delete(target);
            throw;
        }
    }
}
