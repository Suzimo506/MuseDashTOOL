using System.Security.Cryptography;
using MdModManager.Models;

namespace MdModManager.Services;

internal static class ChartDuplicateService
{
    // Zone IDs identify the complete download. A different revision is not an installed copy.
    public static Task<List<LocalChartCopy>> FindBeforeDownloadAsync(string root, MdmcChart chart,
        IChartIndexService index, CancellationToken ct) => Task.Run(async () =>
    {
        IEnumerable<string> paths;
        if (chart is TimingZoneChart zone)
        {
            if (zone.ZoneSize <= 0 || zone.Id is not { Length: 64 }) return [];
            paths = Scan(root, ct).GetValueOrDefault(zone.ZoneSize) ?? [];
        }
        else
            paths = index.FindDuplicatesByTitle(chart.Title).Select(c => c.FilePath)
                .Distinct(StringComparer.OrdinalIgnoreCase);

        var copies = new List<LocalChartCopy>();
        // Preserve a user-created category when both loose and classified copies exist.
        foreach (var path in paths.OrderBy(p => string.Equals(root, Path.GetDirectoryName(p), StringComparison.OrdinalIgnoreCase))
                     .ThenBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var digest = await TryLocalDigestAsync(root, path, ct, chart);
            if (digest != null) copies.Add(new(path, digest));
        }
        return copies;
    }, ct);

    internal static async Task<string?> TryLocalDigestAsync(string root, string path, CancellationToken ct,
        MdmcChart? chart = null)
    {
        try
        {
            if (!IsLibraryFile(root, path)) return null;
            // Keep the file stable while reading its current metadata and digest. The index
            // may refer to a different chart that used to occupy this path.
            await using var stream = File.OpenRead(path);
            if (stream.Length == 0) return null;
            if (chart != null && chart is not TimingZoneChart)
            {
                var local = ChartService.ReadMetadata(path);
                if (!MatchesMetadata(local, chart.Title, chart.Artist, chart.Charter, chart.DifficultyLabels))
                    return null;
            }
            var digest = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
            return chart is TimingZoneChart zone && !digest.Equals(zone.Id, StringComparison.OrdinalIgnoreCase)
                ? null : digest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null; // A stale or unreadable candidate should not block a download.
        }
    }

    private static bool MatchesMetadata(ChartInfo local, string title, string? artist, string? charter,
        IEnumerable<string> difficulties)
    {
        static bool Same(string? a, string? b) => !string.IsNullOrWhiteSpace(a)
            && string.Equals(a.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
        static IEnumerable<string> Levels(IEnumerable<string> values) => values
            .Where(d => !string.IsNullOrWhiteSpace(d) && d.Trim() != "0" && ChartFeatures.Marker(d) == default)
            .Select(d => d.Trim()).Order(StringComparer.OrdinalIgnoreCase);

        return Same(local.Name, title) && Same(local.MusicAuthor, artist) && Same(local.ChartAuthor, charter)
            && Levels(local.Difficulties).SequenceEqual(Levels(difficulties), StringComparer.OrdinalIgnoreCase);
    }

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
            if (await TryLocalDigestAsync(root, copy.Path, ct) != copy.Digest)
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
                if (!MatchesMetadata(local, incoming.Name, incoming.MusicAuthor, incoming.ChartAuthor,
                    incoming.Difficulties)) continue;
            }
            result.Add(copy.Path);
        }
        return result;
    }

    internal static async Task<List<IGrouping<string, LocalChartCopy>>> FindExactCopiesAsync(string root,
        IReadOnlySet<string> knownPaths, CancellationToken ct)
    {
        var matches = new List<IGrouping<string, LocalChartCopy>>();
        foreach (var files in Scan(root, ct).Values)
        {
            if (files.Count < 2) continue;
            var candidates = files.Where(knownPaths.Contains).ToArray();
            if (candidates.Length < 2) continue;
            var copies = new List<LocalChartCopy>();
            foreach (var path in candidates)
            {
                ct.ThrowIfCancellationRequested();
                var digest = await TryLocalDigestAsync(root, path, ct);
                if (digest != null) copies.Add(new(path, digest));
            }
            matches.AddRange(copies.GroupBy(c => c.Digest).Where(g => g.Count() > 1));
        }
        return matches;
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
            if (digest == await TryLocalDigestAsync(root, path, ct))
                return Path.GetRelativePath(root, path);
        }
        return null;
    }, ct);

    internal static async Task<string> DigestAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
    }
}
