using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;
using MdModManager.Views;
using System.Globalization;

namespace MdModManager.ViewModels;

public interface IZoneChartActions
{
    IAsyncRelayCommand<TimingZoneChart> PreviewCommand { get; }
    IAsyncRelayCommand<TimingZoneChart> DownloadChartCommand { get; }
}

public sealed partial class TimingZoneViewModel(
    IConfigService config,
    INotificationService notifications,
    IDownloadManagerService downloads,
    ChartDownloadViewModel player) : ObservableObject, IZoneChartActions
{
    private CancellationToken _pageToken;
    private CancellationTokenSource? _request;
    private string _query = "";
    private IList<TimingZoneChart>? _source;
    private readonly ZonePageCache _pages = new();
    private string _shownFilter = "";
    private int _shownRevision = -1;
    private int _shownSession = -1;
    private bool _uploadEnabled;
    public bool IsLobby { get; private init; }
    private bool IsFavorites { get; init; }
    [ObservableProperty] private int _favoriteCount;
    [ObservableProperty] private bool _needsLogin;

    internal TimingZoneViewModel CreateFavorites() => new(config, notifications, downloads, player) { IsFavorites = true };

    internal void ClearFavorites()
    {
        _request?.Cancel();
        if (_source?.Any(c => c.IsPlaying) == true) player.StopPlayback();
        _source = null;
        Charts = [];
        Page = TotalPages = 1;
        SearchText = _query = "";
        FavoriteCount = 0;
        Message = Hint = "";
        LoadFailed = TransfersEnabled = false;
    }

    internal Task UpdateFavoritesAsync()
    {
        if (_source != null)
        {
            var remaining = _source.Where(c => c.Liked).ToList();
            FavoriteCount = Math.Max(0, FavoriteCount - (_source.Count - remaining.Count));
            _source = Charts = remaining;
        }
        return LoadAsync(Page, _query);
    }

    // The expanded list shares the preview request, not the main zone's search, paging or filters.
    internal TimingZoneViewModel CreateLobby() => new(config, notifications, downloads, player) { IsLobby = true };

    internal Task StartLobbyAsync(Task<TimingZoneService.ChartListing>? firstPage, CancellationToken ct)
    {
        _pageToken = ct;
        return LoadAsync(1, "", firstPage is { IsFaulted: false, IsCanceled: false } ? firstPage : null);
    }

    internal void StopLobbyPreview()
    {
        if (IsLobby && _source?.Any(c => c.IsPlaying) == true) player.StopPlayback();
    }
    public bool EnableMarquee => config.Config.EnableChartNameMarquee;
    private bool CanTransfer => IsPacks ? PackTransfersEnabled : TransfersEnabled;
    [RelayCommand(CanExecute = nameof(CanTransfer), AllowConcurrentExecutions = true)]
    private Task PreviewAsync(TimingZoneChart chart) => player.TogglePreviewCommand.ExecuteAsync(chart);

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _hint = "";
    [ObservableProperty] private string _status = I18nService.Instance["Zone_Connecting"];
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(DownloadChartCommand), nameof(PreviewCommand))]
    private bool _transfersEnabled;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _loadFailed;
    [NotifyCanExecuteChangedFor(nameof(DownloadChartCommand), nameof(PreviewCommand))]
    [NotifyPropertyChangedFor(nameof(ShowPackSearch), nameof(ShowPackBack))]
    [NotifyPropertyChangedFor(nameof(FilterLabel), nameof(ShowActiveFilter))]
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowFilters), nameof(ShowPages))]
    private bool _isPacks;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowFilters))]
    private bool _filtersOpen;
    [ObservableProperty] private bool _timingOnly;
    [ObservableProperty] private bool _videoOnly;
    [ObservableProperty] private bool _talkOnly;
    [ObservableProperty] private bool _previewOnly;
    [ObservableProperty] private string? _minLevel;
    [ObservableProperty] private string? _maxLevel;
    // The multiplayer feed uses a different index and retains its own page controls.
    public bool ShowFilters => IsLobby && FiltersOpen;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasFilters), nameof(FilterLabel), nameof(ShowActiveFilter))]
    private ZoneFilter _filter = ZoneFilter.Empty;

    internal Task ApplyZoneFilterAsync(ZoneFilter filter)
    {
        Filter = filter;
        return LoadAsync(1, SearchText?.Trim() ?? "");
    }
    public bool ShowPages => !IsPacks && TotalPages > 1;
    public bool HasFilters => !IsLobby ? Filter.Active : TimingOnly || VideoOnly || TalkOnly || PreviewOnly ||
                              !string.IsNullOrWhiteSpace(MinLevel) || !string.IsNullOrWhiteSpace(MaxLevel);
    public bool ShowActiveFilter => !IsPacks && HasFilters;
    public string FilterLabel => I18nService.Instance[IsLobby && TotalPages > 1 ? "Zone_FilterPage" :
        !IsPacks && Filter.Active ? "Zone_Filtered" : "Zone_Filter"];
    internal void NotifyNoPackFilters() => notifications.ShowInfo(I18nService.Instance["Zone_NoPackFilters"]);
    public string SortLabel => I18nService.Instance[TotalPages > 1 ? "Zone_SortPage" : "Chart_Sort"];
    public string[] SortOptions { get; } = [I18nService.Instance["Chart_SortRecent"], I18nService.Instance["Chart_SortDownloads"],
        I18nService.Instance["Chart_SortLikes"], I18nService.Instance["Chart_SortTitle"]];
    [ObservableProperty] private int _sortIndex;
    partial void OnSortIndexChanged(int value) => ApplyFilters();
    [ObservableProperty] private IList<TimingZoneChart> _charts = [];
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(PreviousCommand), nameof(NextCommand), nameof(FirstCommand), nameof(LastCommand))]
    private int _page = 1;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(LastCommand))]
    [NotifyPropertyChangedFor(nameof(ShowPages), nameof(FilterLabel), nameof(SortLabel))]
    private int _totalPages = 1;

    [RelayCommand] private async Task ShowSinglesAsync()
    {
        if (!IsPacks) return;
        IsPacks = false;
        await LoadAsync(Page, _query);
    }
    [RelayCommand] private async Task ShowPacksAsync()
    {
        if (IsPacks) return;
        IsPacks = true;
        await RequestPacksAsync(null);
    }
    internal void ToggleLobbyFilters() => FiltersOpen = !FiltersOpen;
    partial void OnIsPacksChanged(bool value)
    {
        player.StopPlayback();
        if (!value) ClosePack();
    }

    partial void OnTimingOnlyChanged(bool value) => ApplyFilters();
    partial void OnVideoOnlyChanged(bool value) => ApplyFilters();
    partial void OnTalkOnlyChanged(bool value) => ApplyFilters();
    partial void OnPreviewOnlyChanged(bool value) => ApplyFilters();
    partial void OnMinLevelChanged(string? value) => ApplyFilters();
    partial void OnMaxLevelChanged(string? value) => ApplyFilters();

    [RelayCommand]
    private void ResetFilters()
    {
        TimingOnly = VideoOnly = TalkOnly = PreviewOnly = false;
        MinLevel = MaxLevel = null;
    }

    private static bool TryLevel(string value, out decimal level) =>
        decimal.TryParse(value.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out level);

    private static IList<TimingZoneChart> SortCharts(IList<TimingZoneChart> source, int index) => index switch
    {
        1 => source.OrderByDescending(c => c.DownloadCount).ToList(),
        2 => source.OrderByDescending(c => c.LikesCount).ToList(),
        3 => source.OrderBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase).ToList(),
        _ => source
    };

    private void ApplyFilters()
    {
        OnPropertyChanged(nameof(HasFilters));
        OnPropertyChanged(nameof(ShowActiveFilter));
        if (_source is null) return;
        var lower = 0m;
        var upper = decimal.MaxValue;
        var hasMin = !string.IsNullOrWhiteSpace(MinLevel);
        var hasMax = !string.IsNullOrWhiteSpace(MaxLevel);
        var valid = (!hasMin || TryLevel(MinLevel!, out lower)) &&
                    (!hasMax || TryLevel(MaxLevel!, out upper)) && lower <= upper;

        bool Matches(TimingZoneChart chart) =>
            (!TimingOnly || chart.Features.HasTiming) &&
            (!VideoOnly || chart.Features.HasVideo) &&
            (!TalkOnly || chart.Features.HasTalk) &&
            (!PreviewOnly || chart.HasPreview) &&
            ((!hasMin && !hasMax) || chart.DifficultyLabels.Any(label =>
                TryLevel(label.Trim().TrimEnd('+'), out var level) && level >= lower && level <= upper));

        var visible = !IsLobby || !HasFilters ? _source : valid ? _source.Where(Matches).ToList() : [];
        if (_source.Any(c => c.IsPlaying && !visible.Contains(c))) player.StopPlayback();
        Charts = SortCharts(visible, SortIndex);
        var text = I18nService.Instance;
        Message = !valid ? text["Zone_InvalidRange"] : Charts.Count > 0 ? ""
            : HasFilters ? text["Zone_NoFiltered"] : _query.Length > 0 ? text["Zone_NoMatch"] : text["Zone_Empty"];
        Hint = Charts.Count == 0 && !HasFilters && _query.Length == 0
            ? text[_uploadEnabled ? "Zone_First" : "Zone_Coming"] : "";
        if (IsFavorites && Charts.Count == 0 && _query.Length == 0)
        {
            Message = text["Favorites_Empty"];
            Hint = text["Favorites_Hint"];
        }
    }

    internal event Action? SharedReady;
    internal TimingZoneChart? SharedChart { get; set; }
    internal async Task OpenSharedAsync(string id, CancellationToken ct)
    {
        IsPacks = false;
        Filter = ZoneFilter.Empty;
        ResetFilters();
        TimingUploadPage.Uploaded -= OnUploaded;
        TimingUploadPage.Uploaded += OnUploaded;
        _pageToken = ct;
        SharedChart = null;
        SearchText = "#" + id;
        await LoadAsync(1, SearchText, refresh: true);
        if (ct.IsCancellationRequested || SearchText != "#" + id) return;
        SharedChart = Charts.FirstOrDefault(c => c.Uid.ToString(CultureInfo.InvariantCulture) == id);
        SharedReady?.Invoke();
        if (SharedChart == null && Charts.Count == 0 && !LoadFailed)
            notifications.ShowInfo(I18nService.Instance["Share_Unavailable"]);
    }

    public Task InitializeAsync(CancellationToken ct)
    {
        SharedChart = null;
        TimingUploadPage.Uploaded -= OnUploaded;
        TimingUploadPage.Uploaded += OnUploaded;
        _pageToken = ct;
        SearchText = _query;
        return IsPacks ? RequestPacksAsync(null) : LoadAsync(Page, _query);
    }

    private void OnUploaded() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        IsPacks = false;
        Filter = ZoneFilter.Empty;
        ResetFilters();
        SearchText = _query = "";
        Page = 1;
        if (!_pageToken.IsCancellationRequested)
            _ = LoadAsync(1, "");
    });


    [RelayCommand]
    private Task SearchAsync() => LoadAsync(1, SearchText?.Trim() ?? "");

    [RelayCommand]
    private Task ClearSearchAsync()
    {
        SearchText = "";
        return LoadAsync(1, "");
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync(Page, _query, refresh: true);

    private Task ChangePageAsync(int page) => IsLoading ? Task.CompletedTask : LoadAsync(page, _query);
    [RelayCommand] private Task JumpPageAsync(int page) => ChangePageAsync(page);
    private bool CanGoBack => Page > 1;
    private bool CanGoForward => Page < TotalPages;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private Task FirstAsync() => ChangePageAsync(1);

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private Task LastAsync() => ChangePageAsync(TotalPages);

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private Task PreviousAsync() => ChangePageAsync(Page - 1);

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private Task NextAsync() => ChangePageAsync(Page + 1);

    private async Task LoadAsync(int page, string query, Task<TimingZoneService.ChartListing>? firstPage = null,
        bool refresh = false)
    {
        if (IsFavorites)
        {
            NeedsLogin = TimingUploadPage.Username == null;
            if (NeedsLogin)
            {
                ClearFavorites();
                Message = I18nService.Instance["Favorites_Login"];
                return;
            }
        }
        if (!IsFavorites || _source?.Any(c => c.IsPlaying) == true) player.StopPlayback();
        _request?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_pageToken);
        _request = request;
        LoadFailed = false;
        // Keep the visible page and its scroll offset until the replacement is ready.
        var filter = Filter;
        var revision = TimingZoneService.CatalogRevision;
        var session = TimingUploadPage.SessionVersion;
        var zone = !IsLobby && !IsFavorites;
        bool paging = query == _query && _source != null && (zone
            ? _shownFilter == filter.Query && _shownRevision == revision && _shownSession == session
            : page != Page || IsFavorites && _source.Count > 0);
        try
        {
            Task<TimingZoneService.ChartListing> Fetch(int number) => IsFavorites
                ? TimingZoneService.FavoritesAsync(number, query, request.Token,refresh)
                : IsLobby
                ? TimingZoneService.FetchLobbyAsync(number, query, request.Token,refresh)
                : _pages.GetAsync(new(number, query, filter.Query),
                    token => TimingZoneService.FetchAsync(number, query, token, filter), request.Token, refresh);
            var pending = firstPage?.WaitAsync(request.Token) ?? Fetch(page);
            IsLoading = !pending.IsCompletedSuccessfully;
            if (!paging && IsLoading)
            {
                _source = null;
                _query = query;
                Message = I18nService.Instance["Zone_Loading"];
                Hint = "";
                Charts = [];
                if (IsFavorites) FavoriteCount = 0;
            }
            var result = await pending;
            if (page > result.TotalPages)
            {
                page = result.TotalPages;
                result = await Fetch(page);
            }
            request.Token.ThrowIfCancellationRequested();
            _query = query;
            _shownFilter = filter.Query;
            _shownRevision = revision;
            _shownSession = session;
            if (zone && ReferenceEquals(_source, result.Charts)) return;
            Page = page;
            TotalPages = result.TotalPages;
            if (IsFavorites) FavoriteCount = result.Total;
            TransfersEnabled = result.TransfersEnabled;
            _uploadEnabled = TransfersEnabled && result.UploadEnabled;
            Status = _uploadEnabled ? I18nService.Instance["Zone_Status"]
                : TransfersEnabled ? I18nService.Instance["Zone_OnlyDownload"]
                : I18nService.Instance["Zone_ViewOnly"];
            _source = result.Charts;
            ApplyFilters();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (!request.IsCancellationRequested)
            {
                if (paging)
                {
                    notifications.ShowFailure(I18nService.Instance["Zone_FailedLoad"], I18nService.Instance["Charts_Retry"]);
                    return;
                }
                TransfersEnabled = false;
                LoadFailed = true;
                Status = I18nService.Instance["Zone_Offline"];
                Message = e is InvalidOperationException ? e.Message : I18nService.Instance["Zone_FailedLoad"];
            }
        }
        finally
        {
            if (_request == request)
            {
                _request = null;
                IsLoading = false;
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanTransfer), AllowConcurrentExecutions = true)]
    private async Task DownloadChartAsync(TimingZoneChart chart)
    {
        var ct = _pageToken;
        var window = (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as MainWindow;
        try
        {
            await downloads.EnqueueDownloadAsync(chart, ct: ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (window != null) await window.ShowMessageBoxAsync(e.Message);
            else notifications.ShowFailure(I18nService.Instance["Zone_AuthFailed"], e.Message);
        }
    }
}
