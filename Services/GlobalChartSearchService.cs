using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MdModManager.Helpers;
using MdModManager.Models;

namespace MdModManager.Services;

public interface IGlobalChartSearchService
{
    Task<IReadOnlyList<GlobalChartSearchServiceResult>> SearchAsync(string query, CancellationToken ct = default);
}

public sealed class GlobalChartSearchService : IGlobalChartSearchService
{
    private const int RemoteFetchPages = 3;
    private const int MdmcPageSize = 15;
    private readonly IChartDownloadService _chartDownloadService;

    public GlobalChartSearchService(IChartDownloadService chartDownloadService)
    {
        _chartDownloadService = chartDownloadService;
    }

    public async Task<IReadOnlyList<GlobalChartSearchServiceResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        var trimmedQuery = query.Trim();
        if (string.IsNullOrWhiteSpace(trimmedQuery))
            return Array.Empty<GlobalChartSearchServiceResult>();

        var sources = await Task.WhenAll(SearchSourceAsync(trimmedQuery, GlobalChartSource.Zone, ct),
            SearchSourceAsync(trimmedQuery, GlobalChartSource.Mdmc, ct),
            SearchSourceAsync(trimmedQuery, GlobalChartSource.Lobby, ct));
        ct.ThrowIfCancellationRequested();
        return Merge(sources);
    }

    internal static int Priority(GlobalChartSource source) => source switch
    {
        GlobalChartSource.Zone => 0,
        GlobalChartSource.Mdmc => 1,
        _ => 2
    };

    // Keep the preferred source before sorting or paging. A shared title alone is not a match.
    internal static IReadOnlyList<GlobalChartSearchServiceResult> Merge(IEnumerable<GlobalChartSearchServiceResult> sources)
    {
        var merged = new List<GlobalChartSearchServiceResult>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var metadata = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var withoutHash = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources.OrderBy(s => Priority(s.Source)))
        {
            var keep = new List<GlobalChartSearchResult>();
            var keys = new List<(string? Hash, string? Info)>();
            foreach (var item in source.Results)
            {
                if (item.MdmcChart is not { } chart) continue;
                if (chart is TimingZoneChart && chart.Id.Length == 64 && !ids.Add(chart.Id)) continue;
                var sheets = chart.Sheets.Where(s => s.HasDifficulty).ToArray();
                string? hash = sheets.Length > 0 && sheets.All(s => s.ChartHash is { Length: 32 })
                    ? string.Join(",", sheets.Select(s => s.ChartHash).Order(StringComparer.OrdinalIgnoreCase)) : null;
                var levels = chart.DifficultyLabels.Select(d => d.Trim()).Order(StringComparer.OrdinalIgnoreCase);
                string? info = !string.IsNullOrWhiteSpace(item.Title) && !string.IsNullOrWhiteSpace(item.Artist)
                    && !string.IsNullOrWhiteSpace(item.Charter) && levels.Any()
                    ? ExploreRanking.Key(item.Title, item.Artist, item.Charter) + "\n" + string.Join(",", levels) : null;
                // MDMC can lack sheet hashes. Avoid merging two distinct hashed charts on metadata alone.
                var duplicate = hash != null && hashes.Contains(hash)
                    || info != null && (hash == null ? metadata : withoutHash).Contains(info);
                keys.Add((hash, info));
                if (!duplicate) keep.Add(item);
            }
            foreach (var (hash, info) in keys)
            {
                if (hash != null) hashes.Add(hash);
                if (info != null) (hash == null ? withoutHash : metadata).Add(info);
            }
            merged.Add(source.Status == GlobalChartSourceStatus.Ready
                ? BuildResult(source.Source, source.SourceName, keep) : source with { Results = keep });
        }
        return merged;
    }

    private async Task<GlobalChartSearchServiceResult> SearchSourceAsync(
        string query, GlobalChartSource source, CancellationToken ct)
    {
        var i18n = I18nService.Instance;
        var (name, error) = source switch
        {
            GlobalChartSource.Mdmc => ("MDMC", i18n["Search_MdmcIncomplete"]),
            GlobalChartSource.Zone => (i18n["Zone_Title"], i18n["Search_ZoneError"]),
            GlobalChartSource.Lobby => (i18n["Explore_Lobby"], i18n["Search_LobbyError"]),
            _ => throw new ArgumentOutOfRangeException(nameof(source))
        };
        var results = new List<GlobalChartSearchResult>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            for (var page = 1; page <= RemoteFetchPages; page++)
            {
                IEnumerable<MdmcChart> charts;
                int pages;
                if (source == GlobalChartSource.Mdmc)
                {
                    var listing = await _chartDownloadService.FetchChartsAsync(
                        page, "likes", "desc", query, false, budget.Token, MdmcPageSize);
                    charts = listing.charts;
                    pages = listing.charts.Count < MdmcPageSize ? page : listing.totalPages;
                }
                else
                {
                    var listing = source == GlobalChartSource.Lobby
                        ? await TimingZoneService.FetchLobbyAsync(page, query, budget.Token)
                        : await TimingZoneService.FetchAsync(page, query, budget.Token);
                    charts = listing.Charts;
                    pages = listing.TotalPages;
                }

                var previous = results.Count;
                foreach (var chart in charts)
                {
                    if (!string.IsNullOrWhiteSpace(chart.Id) && !seen.Add(chart.Id)) continue;
                    results.Add(new GlobalChartSearchResult { Source = source, SourceName = name, MdmcChart = chart });
                }
                if (page >= pages || results.Count == previous) break;
            }
            return BuildResult(source, name, results);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            RuntimeLog.Write("GlobalChartSearchService", $"{source} search failed: {ex.GetType().Name}");
            return new(source, name, results,
                results.Count == 0 ? GlobalChartSourceStatus.Error : GlobalChartSourceStatus.Warning, error);
        }
    }

    private static GlobalChartSearchServiceResult BuildResult(
        GlobalChartSource source,
        string sourceName,
        IReadOnlyList<GlobalChartSearchResult> results)
    {
        var message = results.Count == 0 ? I18nService.Instance["Search_Nothing"] : string.Format(I18nService.Instance["Search_Matched"], results.Count);
        return new GlobalChartSearchServiceResult(source, sourceName, results, GlobalChartSourceStatus.Ready, message);
    }
}
