using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;

namespace MdModManager.ViewModels;

public sealed partial class ZonePackCard : ObservableObject
{
    internal ZonePackCard(IReadOnlyList<TimingZoneService.PackInfo> items)
    {
        var first = items[0];
        Uid = first.PackUid;
        Version = first.Version;
        Maintainer = first.Maintainer ?? "";
        if (first.MaintainerProfile is { Length: 32 } profile && profile.All(char.IsAsciiHexDigit))
            Portrait = new AvatarRef(profile, 0, first.MaintainerAvatar);
        Series = first.Series;
        var covers = items.SelectMany(p => p.Covers ?? [p.CoverId ?? ""])
            .Where(id => id.Length == 64 && id.All(char.IsAsciiHexDigit)).Distinct()
            .Take(3).Select(TimingZoneService.CoverUrl).ToArray();
        Front = covers.ElementAtOrDefault(0);
        Middle = covers.ElementAtOrDefault(1);
        Back = covers.ElementAtOrDefault(2);
        Title = items.Count > 1 ? first.Series! : first.Title;
        CoverUrl = (items.Count > 1 ? first.SeriesArtwork : first.Artwork)
            ?? (first.CoverId is { Length: 64 } id ? TimingZoneService.CoverUrl(id) : null);
        Description = items.Count > 1 ? string.Format(I18nService.Instance["Zone_PackSeries"], items.Count)
            : first.Description?.Trim() ?? "";
        Size = items.Sum(i => i.Size);
        TrackCount = items.Sum(i => i.ChartCount);
        Editions = items.Count > 1 ? items.Select(i => new ZonePackCard([i])).ToList() : [];
    }

    public long Uid { get; }
    public string Title { get; }
    [ObservableProperty] private string? _coverUrl;
    public string? Series { get; }
    internal string? Version { get; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Initial))] private string _maintainer = "";
    [ObservableProperty] private AvatarRef? _portrait;
    public string Initial => Maintainer.Length == 0 ? "♪" :
        System.Globalization.StringInfo.GetNextTextElement(Maintainer).ToUpperInvariant();
    public string? Front { get; }
    public string? Middle { get; }
    public string? Back { get; }
    [ObservableProperty] private string _description = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SizeLabel))]
    private long _size;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TrackLabel))]
    private int _trackCount;
    public string TrackLabel => string.Format(I18nService.Instance["Zone_TrackCount"], TrackCount);
    public string SizeLabel => $"{Size / 1048576d:0.#} MiB";
    public IList<ZonePackCard> Editions { get; }
    public bool IsSeries => Editions.Count > 0;
    [ObservableProperty] private bool _selected;

    internal bool Matches(string query) => Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || query == $"#{Uid}" || Editions.Any(e => e.Matches(query));
}

public sealed partial class TimingZoneViewModel
{
    // Ignore signature rotation. A different content path or portrait version is a
    // real edit and can be applied without recreating cards or interrupting playback.
    private bool _checkingArt;
    internal async Task CheckArtworkAsync()
    {
        if (_checkingArt || !IsPacks || PackLoading || _catalog.Count == 0 || _pageToken.IsCancellationRequested) return;
        var catalog = _catalog;
        _checkingArt = true;
        try
        {
            var latest = await TimingZoneService.FetchPacksAsync(_pageToken, refresh: true);
            if (catalog != _catalog || !IsPacks) return;
            var byId = latest.ToDictionary(p => p.PackUid);
            foreach (var card in catalog.SelectMany(p => p.Editions.Prepend(p)))
            {
                if (!byId.TryGetValue(card.Uid, out var item)) continue;
                var next = card.IsSeries ? item.SeriesArtwork : item.Artwork;
                if (next != null && next.Split('?')[0] != card.CoverUrl?.Split('?')[0]) card.CoverUrl = next;
                if (!card.IsSeries) card.Description = item.Description?.Trim() ?? "";
                card.Maintainer = item.Maintainer ?? "";
                card.Portrait = item.MaintainerProfile is { Length: 32 } profile && profile.All(char.IsAsciiHexDigit)
                    ? new AvatarRef(profile, 0, item.MaintainerAvatar) : null;
            }
        }
        catch (Exception) { /* Offline: keep the artwork and retry on the next tick. */ }
        finally { _checkingArt = false; }
    }

    private CancellationTokenSource? _packRequest;
    private IReadOnlyList<ZonePackCard> _catalog = [];

    [ObservableProperty] private string _packQuery = "";
    [ObservableProperty] private IReadOnlyList<ZonePackCard> _packs = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowPackBack), nameof(ShowPackSearch))]
    private ZonePackCard? _selectedPack;
    [ObservableProperty] private ZonePackCard? _currentPack;
    [ObservableProperty] private string _packMessage = "";
    [ObservableProperty] private bool _packFailed;
    [ObservableProperty] private bool _packLoading;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PackViewOnly))]
    private IList<TimingZoneChart> _packTracks = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PackViewOnly)), NotifyCanExecuteChangedFor(nameof(DownloadChartCommand),
        nameof(PreviewCommand))]
    private bool _packTransfersEnabled;

    public bool ShowPackSearch => IsPacks && SelectedPack == null;
    public bool ShowPackBack => IsPacks && SelectedPack != null;
    public bool PackViewOnly => !PackTransfersEnabled && PackTracks.Count != 0;

    partial void OnPackQueryChanged(string value)
    {
        if (!PackLoading && !PackFailed && SelectedPack == null) FilterPacks();
    }

    private void FilterPacks()
    {
        var term = PackQuery?.Trim() ?? "";
        Packs = term.Length == 0 ? _catalog : _catalog.Where(p => p.Matches(term)).ToList();
        PackMessage = Packs.Count != 0 ? "" : I18nService.Instance[
            _catalog.Count == 0 ? "Zone_PacksTitle" : "Zone_PackNoMatch"];
    }

    [RelayCommand] private void ClearPackQuery() => PackQuery = "";

    [RelayCommand]
    private void ClosePack()
    {
        _packRequest?.Cancel();
        _packRequest = null;
        if (PackTracks.Any(t => t.IsPlaying)) player.StopPlayback();
        if (CurrentPack != null) CurrentPack.Selected = false;
        SelectedPack = CurrentPack = null;
        PackTracks = [];
        PackLoading = PackFailed = PackTransfersEnabled = false;
        FilterPacks();
    }

    [RelayCommand] private Task LoadPacksAsync() => RequestPacksAsync(null, refresh: true);

    internal Task OpenPackAsync(ZonePackCard pack)
    {
        SelectedPack = pack;
        return RequestPacksAsync(pack.Editions.FirstOrDefault(e => e.Matches(PackQuery?.Trim() ?? ""))
                                 ?? pack.Editions.FirstOrDefault() ?? pack);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PickEditionAsync(ZonePackCard edition) =>
        CurrentPack == edition ? Task.CompletedTask : RequestPacksAsync(edition);

    private async Task RequestPacksAsync(ZonePackCard? target, bool refresh = false)
    {
        _packRequest?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_pageToken);
        _packRequest = request;
        var ct = request.Token;
        if (PackTracks.Any(t => t.IsPlaying)) player.StopPlayback();
        PackTracks = [];
        PackFailed = PackTransfersEnabled = false;
        PackLoading = true;
        PackMessage = I18nService.Instance["Packs_Loading"];
        try
        {
            if (target == null)
            {
                var previous = CurrentPack?.Uid;
                Packs = [];
                var result = await TimingZoneService.FetchPacksAsync(ct, refresh);
                ct.ThrowIfCancellationRequested();
                _catalog = result.GroupBy(p => string.IsNullOrWhiteSpace(p.Series) ? $"#{p.PackUid}" : "s:" + p.Series)
                    .Select(g => new ZonePackCard(g.ToArray())).ToList();
                FilterPacks();
                SelectedPack = _catalog.FirstOrDefault(p => p.Uid == previous || p.Editions.Any(e => e.Uid == previous));
                if (SelectedPack == null)
                {
                    CurrentPack = null;
                    return;
                }
                target = SelectedPack.Editions.FirstOrDefault(e => e.Uid == previous) ?? SelectedPack;
            }
            if (CurrentPack != null) CurrentPack.Selected = false;
            CurrentPack = target;
            target.Selected = true;
            PackMessage = I18nService.Instance["Zone_Loading"];
            var list = await TimingZoneService.FetchPackTracksAsync(target.Uid, ct);
            ct.ThrowIfCancellationRequested();
            PackTracks = list.Charts;
            target.TrackCount = list.Charts.Count;
            target.Size = list.Charts.Sum(t => t.ZoneSize);
            if (SelectedPack is { IsSeries: true } series)
            {
                series.TrackCount = series.Editions.Sum(p => p.TrackCount);
                series.Size = series.Editions.Sum(p => p.Size);
            }
            PackTransfersEnabled = list.TransfersEnabled;
            PackMessage = list.Charts.Count > 0 ? "" : I18nService.Instance["Packs_NoCharts"];
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            if (ct.IsCancellationRequested) return;
            PackFailed = true;
            PackMessage = I18nService.Instance["Zone_PackFailed"];
        }
        finally
        {
            if (_packRequest == request)
            {
                _packRequest = null;
                PackLoading = false;
            }
        }
    }
}
