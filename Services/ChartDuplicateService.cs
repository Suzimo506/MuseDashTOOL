using System.Security.Cryptography;
using MdModManager.Models;

namespace MdModManager.Services;

internal static class ChartDuplicateService
{
    // The title is enough to warn, never enough to remove a file.
    public static Task<List<LocalChartCopy>> FindBeforeDownloadAsync(string root, MdmcChart chart,
        IChartIndexService index, CancellationToken ct) => Task.Run(async () =>
    {
        var paths = index.FindDuplicatesByTitle(chart.Title).Select(c => c.FilePath)
            .Where(path => IsLibraryFile(root, path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (chart is TimingZoneChart zone)
        {
            var files = Scan(root, ct);
            foreach (var path in files.GetValueOrDefault(zone.ZoneSize) ?? [])
                if (zone.Id.Equals(await DigestAsync(path, ct), StringComparison.OrdinalIgnoreCase))
                    paths.Add(path);
        }

        var copies = new List<LocalChartCopy>();
        // Preserve a user-created category when both loose and classified copies exist.
        foreach (var path in paths.OrderBy(p => string.Equals(root, Path.GetDirectoryName(p), StringComparison.OrdinalIgnoreCase))
                     .ThenBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            copies.Add(new(path, await DigestAsync(path, ct)));
        }
        return copies;
    }, ct);

    private static bool IsLibraryFile(string root, string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || !file.Extension.Equals(".mdm", StringComparison.OrdinalIgnoreCase)
            || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        var dir = file.Directory!;
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        return dir.FullName.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            (dir.Parent?.FullName.Equals(root, StringComparison.OrdinalIgnoreCase) == true &&
                File.Exists(Path.Combine(dir.FullName, "pack.json")));
    }

    // Recheck both the on-disk snapshot and the actual downloaded chart, not the server listing.
    public static Task<List<string>> GetReplacementsAsync(DownloadTaskItem item, CancellationToken ct)
        => item.ConfirmedCopies.Count == 0 ? Task.FromResult(new List<string>())
            : Task.Run(() => MatchConfirmedCopiesAsync(item, ct), ct);

    private static async Task<List<string>> MatchConfirmedCopiesAsync(DownloadTaskItem item, CancellationToken ct)
    {
        var root = Path.GetDirectoryName(item.DestinationPath)!;
        var result = new List<string>();
        var digest = await DigestAsync(item.PartialDownloadPath, ct);
        ChartInfo? incoming = null;
        foreach (var copy in item.ConfirmedCopies)
        {
            if (!IsLibraryFile(root, copy.Path) || await DigestAsync(copy.Path, ct) != copy.Digest)
                continue;
            if (digest != copy.Digest)
            {
                if (incoming == null)
                {
                    using var zip = System.IO.Compression.ZipFile.OpenRead(item.PartialDownloadPath);
                    if (!zip.Entries.Any(e => e.Length > 0 && CustomChartMigrationService.IsChartMapFile(e.Name)))
                        throw new InvalidDataException(I18nService.Instance["Duplicate_NoMap"]);
                    incoming = ChartService.ReadMetadata(item.PartialDownloadPath);
                }
                var local = ChartService.ReadMetadata(copy.Path);
                if (!Same(incoming.Name, local.Name) || !Same(incoming.ChartAuthor, local.ChartAuthor)
                    || !Same(incoming.MusicAuthor, local.MusicAuthor)) continue;
            }
            result.Add(copy.Path);
        }
        return result;

        static bool Same(string? a, string? b) => !string.IsNullOrWhiteSpace(a)
            && string.Equals(a.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static Task<string?> FindDownloadedCopyAsync(DownloadTaskItem item, CancellationToken ct)
        => FindAsync(Path.GetDirectoryName(item.DestinationPath)!, new FileInfo(item.PartialDownloadPath).Length,
            item.PartialDownloadPath, item.Batch, ct);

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

    private static Task<string?> FindAsync(string root, long size, string partial,
        DownloadBatch? batch, CancellationToken ct) => Task.Run<string?>(async () =>
    {
        var files = batch?.FilesBySize ?? Scan(root, ct);
        if (batch != null) batch.FilesBySize = files;
        if (!files.TryGetValue(size, out var candidates)) return null;
        var digest = await DigestAsync(partial, ct);
        foreach (var path in candidates)
        {
            ct.ThrowIfCancellationRequested();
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
