using System.Security.Cryptography;
using MdModManager.Models;

namespace MdModManager.Services;

internal static class ChartDuplicateService
{
    public static Task<string?> FindZoneCopyAsync(string? gamePath, TimingZoneChart chart, CancellationToken ct)
        => string.IsNullOrWhiteSpace(gamePath) ? Task.FromResult<string?>(null)
            : FindAsync(Path.Combine(gamePath, "Custom_Albums"), chart.ZoneSize, chart.Id, null, null, ct);

    public static Task<string?> FindDownloadedCopyAsync(DownloadTaskItem item, CancellationToken ct)
        => FindAsync(Path.GetDirectoryName(item.DestinationPath)!, new FileInfo(item.PartialDownloadPath).Length,
            null, item.PartialDownloadPath, item.Batch, ct);

    // Match ChartService's root and classified folders without decoding covers or opening every MDM.
    private static Dictionary<long, List<string>> Scan(string root, CancellationToken ct)
    {
        var files = new Dictionary<long, List<string>>();
        var directory = new DirectoryInfo(root);
        if (!directory.Exists) return files;
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        var folders = directory.EnumerateDirectories("*", options)
            .Where(dir => File.Exists(Path.Combine(dir.FullName, "pack.json"))).Prepend(directory);
        foreach (var folder in folders)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var file in folder.EnumerateFiles("*.mdm", options))
            {
                ct.ThrowIfCancellationRequested();
                if (!files.TryGetValue(file.Length, out var paths)) files[file.Length] = paths = [];
                paths.Add(file.FullName);
            }
        }
        return files;
    }

    internal static void Track(DownloadBatch batch, string path, long length)
    {
        if (batch.FilesBySize is not { } files) return;
        if (!files.TryGetValue(length, out var paths)) files[length] = paths = [];
        paths.Add(path);
    }

    private static Task<string?> FindAsync(string root, long size, string? digest, string? partial,
        DownloadBatch? batch, CancellationToken ct) => Task.Run<string?>(async () =>
    {
        var files = batch?.FilesBySize ?? Scan(root, ct);
        if (batch != null) batch.FilesBySize = files;
        IEnumerable<string> candidates = size > 0
            ? files.GetValueOrDefault(size) ?? []
            : files.Values.SelectMany(paths => paths);
        foreach (var path in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (digest == null) digest = await DigestAsync(partial!, ct);
            try
            {
                if (digest.Equals(await DigestAsync(path, ct), StringComparison.OrdinalIgnoreCase))
                    return Path.GetRelativePath(root, path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                RuntimeLog.Write("ChartDuplicate", $"跳过无法读取的谱面 {Path.GetFileName(path)}: {ex.Message}");
            }
        }
        return null;
    }, ct);

    internal static async Task<string> DigestAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
    }
}
