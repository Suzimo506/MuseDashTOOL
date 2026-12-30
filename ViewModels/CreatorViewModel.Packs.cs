using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;
using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;

namespace MdModManager.ViewModels;

public sealed record PackApplication(string Title, long PackUid, string Status, long Submitted, long? Decided, int Tracks, string? Reason, string? ReturnId = null, string? ReviewId = null)
{
    private static string Text(string key) => I18nService.Instance["Pack_" + key];
    private static string Date(long value) => DateTimeOffset.FromUnixTimeSeconds(value).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public bool Pending => Status == "pending";
    public bool Returned => Status == "rejected";
    public string State => Text(Pending ? PackUid > 0 ? "Updating" : "Reviewing" : Returned ? "Returned" : "Approved");
    public string Details => string.Format(Text(PackUid > 0 ? "EditSummary" : "NewSummary"), Tracks, PackUid);
    public string SubmittedAt => string.Format(Text("SubmittedAt"),Date(Submitted));
    public string? DecidedAt => Decided is long at ? string.Format(Text("DecidedAt"),Date(at)) : null;
    public string? Feedback => Returned ? (string.IsNullOrWhiteSpace(Reason) ? Text("NoReason") : Reason) : null;
}

public sealed partial class CreatorViewModel
{
    public sealed record PackReviewPage(long[] PackUids, PackApplication[] Reviews, int Page, int Pages, int Pending);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPack))]
    private bool _showPackHistory;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PackHistoryLabel), nameof(HasPackHistory),
        nameof(PackApplications), nameof(HasReviewPages), nameof(ReviewPageLabel), nameof(ReviewPrev), nameof(ReviewNext), nameof(HasPublishedPacks))]
    private PackReviewPage? _reviewPage;
    public bool HasPackHistory => PackApplications.Length > 0;
    public bool HasPublishedPacks => ReviewPage?.PackUids.Length > 0;
    public PackApplication[] PackApplications => Managing && !Public ? ReviewPage?.Reviews ?? [] : [];
    public string PackHistoryLabel => ReviewPage is { Pending: > 0 } page
        ? string.Format(PackText("WaitingCount"),page.Pending) : PackText("History");
    public bool HasReviewPages => ReviewPage?.Pages > 1;
    public bool ReviewPrev => ReviewPage?.Page > 1;
    public bool ReviewNext => ReviewPage?.Page < ReviewPage?.Pages;
    public string ReviewPageLabel => $"{ReviewPage?.Page} / {ReviewPage?.Pages}";
    private long[] _packIds = [];
    private byte[]? _art;
    private IList<TimingZoneChart> _original = [];
    private int _editSession;
    private int _reviewSession;
    private CancellationTokenSource? _tracksRequest;
    [ObservableProperty] private bool _loadingTracks;
    [ObservableProperty] private bool _tracksFailed;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowProfile))]
    private UploadPaneViewModel? _trackEditor;
    private static string PackText(string key) => I18nService.Instance["Pack_" + key];
    public bool PacksSelected => Category == "Pack";
    [ObservableProperty] private string _packQuery = "";
    [ObservableProperty] private int _packSort;
    private TimingZoneService.PackInfo[] _profilePacks = [];
    partial void OnPackSortChanged(int value)
    {
        if (value >= 0 && !Managing && PacksSelected && !Busy) FilterPacks();
    }
    [RelayCommand] private void FilterPacks()
    {
        if (Managing || !PacksSelected || Busy) return;
        ShowPacks(null, false);
    }
    [ObservableProperty] private IReadOnlyList<ZonePackCard> _maintained = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPack), nameof(HasSeries))]
    private ZonePackCard? _activePack;
    public bool HasPack => ActivePack != null && !ShowPackHistory;
    public bool HasSeries => ActivePack?.Series is { Length: > 0 };
    [ObservableProperty] private string _trackQuery = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplaySongs))] private IReadOnlyList<TimingZoneChart> _foundTracks = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplaySongs), nameof(EditingTracks))] private bool _finding;
    public bool EditingTracks => Managing && !Finding;
    public IEnumerable<TimingZoneChart> DisplaySongs => Finding ? FoundTracks : PackSongs;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DescriptionMeter))]
    private string _packDescription = "";
    public string DescriptionMeter => PackDescription == ActivePack?.Description && PackDescription.EnumerateRunes().Count() > 50
        ? PackText("Legacy") : $"{PackDescription.EnumerateRunes().Count()} / 50";
    public string TrackMinimum => PackSongs.Count is > 0 and < 4
        ? string.Format(PackText("Minimum"), 4 - PackSongs.Count) : "";
    partial void OnPackDescriptionChanged(string value) => UpdateDirty();
    private void UpdateDirty() => Dirty = _art != null ||
        PackDescription != (ActivePack?.Description ?? "") || !PackSongs.SequenceEqual(_original);
    [ObservableProperty] private bool _dirty;
    [ObservableProperty] private bool _replaceSeries;
    [ObservableProperty] private Bitmap? _pendingImage;
    public ObservableCollection<TimingZoneChart> PackSongs { get; } = [];

    private void ClearPacks()
    {
        ReviewPage = null;
        ShowPackHistory = false;
        _tracksRequest?.Cancel();
        _tracksRequest = null;
        LoadingTracks = TracksFailed = false;
        CloseTrackEditor();
        Maintained = [];
        _profilePacks = [];
        ActivePack = null;
        _original = [];
        ResetPack();
    }

    private async Task ReadPacksAsync(long? selected = null, int page = 1, bool refresh = false)
    {
        var session = TimingUploadPage.SessionVersion;
        if (Managing && !Public)
        {
            var data = await TimingZoneService.AccountListAsync(ZoneList.Packs,new { assets = "packReviews", page },"reviews",_life.Token,refresh);
            if (_disposed || !PacksSelected || !Managing || session != TimingUploadPage.SessionVersion) return;
            ReviewPage = data.Deserialize<PackReviewPage>(JsonSerializerOptions.Web) ?? throw new InvalidDataException();
            _reviewSession = session;
            _packIds = ReviewPage.PackUids;
            if (!HasPackHistory) ShowPackHistory = false;
            else if (_packIds.Length == 0) ShowPackHistory = true;
            if (ShowPackHistory) return;
        }
        var entries = _packIds.Length == 0 ? [] : await TimingZoneService.FetchPacksAsync(_life.Token,refresh);
        if (!refresh && !Public && _packIds.Any(id => !entries.Any(p => p.PackUid == id)))
            entries = await TimingZoneService.FetchPacksAsync(_life.Token,refresh:true);
        if (_disposed || !PacksSelected || (!Public && session != TimingUploadPage.SessionVersion)) return;
        _profilePacks = entries.Where(p => _packIds.Contains(p.PackUid)).ToArray();
        UpdateCategoryStats();
        ShowPacks(selected,refresh);
    }

    private void ShowPacks(long? selected, bool refresh)
    {
        IEnumerable<TimingZoneService.PackInfo> entries = _profilePacks;
        var query = PackQuery.Trim();
        if (!Managing)
        {
            if (query.Length != 0)
                entries = entries.Where(p => Helpers.SearchHelper.IsMatch($"{p.Title} {p.Series} {p.Description} #{p.PackUid}",query,true));
            entries = entries.OrderByDescending(p => PackSort switch {
                1 => p.LikesCount, 2 => p.DownloadCount, _ => p.UploadedAt
            }).ThenByDescending(p => p.UploadedAt).ThenByDescending(p => p.PackUid);
        }
        Status = "";
        Maintained = entries.Select(p => new ZonePackCard([p])).ToList();
        var first = Maintained.FirstOrDefault(p => p.Uid == selected) ?? Maintained.FirstOrDefault();
        if (first != null) _ = SelectPackAsync(first,refresh);
        else if (HasPackHistory) ShowPackHistory = true;
        else if (!Managing && query.Length != 0)
        {
            _tracksRequest?.Cancel();
            ActivePack = null;
            Status = L("NoMatch");
        }
        else { ClearPacks(); Status = PackText("Empty"); }
    }

    [RelayCommand]
    private Task PackSectionAsync(string section) => RunAsync(async () =>
    {
        if (!Managing || Public || !PacksSelected || TrackEditor != null) return;
        if (Dirty) { Status = PackText("Dirty"); return; }
        if (section == "live" && _packIds.Length == 0) { Status = PackText("Empty"); return; }
        ShowPackHistory = section switch { "history" => true, "live" => false, _ => ShowPackHistory };
        var page = section switch { "prev" => (ReviewPage?.Page ?? 1) - 1,
            "next" => (ReviewPage?.Page ?? 1) + 1, _ => 1 };
        await ReadPacksAsync(ActivePack?.Uid, Math.Max(1,page),section == "refresh");
    });

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PickPackAsync(ZonePackCard item)
    {
        if (_disposed || Busy || ShowLogin || !PacksSelected || TrackEditor != null ||
            !Maintained.Contains(item) || (item == ActivePack && !TracksFailed)) return Task.CompletedTask;
        if (Dirty) { Status = PackText("Dirty"); return Task.CompletedTask; }
        return SelectPackAsync(item,TracksFailed);
    }

    private async Task SelectPackAsync(ZonePackCard item, bool refresh = false)
    {
        _tracksRequest?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        _tracksRequest = request;
        var session = TimingUploadPage.SessionVersion;
        if (ActivePack != null) ActivePack.Selected = false;
        ActivePack = item;
        item.Selected = true;
        LoadingTracks = true;
        TracksFailed = false;
        _original = [];
        ResetPack();
        try
        {
            var list = await TimingZoneService.FetchPackTracksAsync(item.Uid, request.Token,item.Version,refresh);
            if (request.IsCancellationRequested || request != _tracksRequest || !PacksSelected) return;
            if (!Public && session != TimingUploadPage.SessionVersion) { ClearPacks(); return; }
            _original = list.Charts;
            _editSession = session;
            foreach (var song in _original) PackSongs.Add(song);
            RefreshSongActions();
        }
        catch (Exception)
        {
            if (!request.IsCancellationRequested && request == _tracksRequest) TracksFailed = true;
        }
        finally
        {
            if (request == _tracksRequest)
            {
                _tracksRequest = null;
                LoadingTracks = false;
            }
        }
    }

    internal TimingZoneChart? AddedTrack { get; set; }

    internal bool CanOpenTrackUpload => !_disposed && !Busy && Managing && !Public && Login.Ready &&
        PacksSelected && !LoadingTracks && !TracksFailed && TrackEditor == null && HasPack &&
        _editSession == TimingUploadPage.SessionVersion;

    [RelayCommand]
    private void UploadTrack() => OpenTrackUpload(null);

    internal void OpenTrackUpload(string? file)
    {
        if (!CanOpenTrackUpload || ActivePack is not {} pack) return;
        if (PackSongs.Count >= 200) { Status = PackText("Limit"); return; }
        SearchTrackCommand.Cancel();
        TrackEditor = UploadPaneViewModel.ForPack(pack.Title, (song, message) =>
        {
            CloseTrackEditor();
            if (_disposed || pack != ActivePack || !PacksSelected || _editSession != TimingUploadPage.SessionVersion) return;
            if (song != null)
            {
                if (PackSongs.Any(c => c.Uid == song.Uid)) { Status = PackText("Duplicate"); return; }
                AppendTrack(song);
            }
            if (message != null) Status = message;
        }, Portrait, file);
    }

    private void CloseTrackEditor()
    {
        TrackEditor?.Dispose();
        TrackEditor = null;
    }

    [RelayCommand]
    private void ResetPack()
    {
        SearchTrackCommand.Cancel();
        AddedTrack = null;
        PackSongs.Clear();
        foreach (var song in _original) PackSongs.Add(song);
        RefreshSongActions();
        _art = null;
        PendingImage?.Dispose();
        PendingImage = null;
        PackDescription = ActivePack?.Description ?? "";
        OnPropertyChanged(nameof(DescriptionMeter));
        ReplaceSeries = Finding = Dirty = false;
        TrackQuery = "";
        FoundTracks = [];
        Status = "";
    }

    partial void OnTrackQueryChanged(string value) => SearchTrackCommand.Cancel();

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SearchTrackAsync(CancellationToken cancellationToken)
    {
        if (!CanOpenTrackUpload) return;
        var query = TrackQuery.Trim();
        if (query.Length == 0) { CloseSearch(); return; }
        var pack = ActivePack;
        if (query.All(char.IsAsciiDigit)) query = "#" + query;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _life.Token);
        Status = "";
        try
        {
            var result = await TimingZoneService.FetchAsync(1, query, request.Token);
            if (request.IsCancellationRequested || pack != ActivePack || !CanOpenTrackUpload) return;
            FoundTracks = result.Charts.Where(c => c.Uid > 0 && PackSongs.All(x => x.Uid != c.Uid)).ToList();
            Finding = FoundTracks.Count > 0;
            if (!Finding) Status = PackText("NoMatches");
        }
        catch (Exception)
        {
            if (!request.IsCancellationRequested && pack == ActivePack) Status = L("Failed");
        }
    }

    [RelayCommand] private void CloseSearch() { Finding = false; TrackQuery = ""; FoundTracks = []; Status = ""; }

    [RelayCommand] private void AddSong(TimingZoneChart song)
    {
        if (CanOpenTrackUpload && Finding && FoundTracks.Contains(song) && song.Uid > 0) AppendTrack(song);
    }

    private void AppendTrack(TimingZoneChart song)
    {
        if (PackSongs.Count >= 200) { Status = PackText("Limit"); return; }
        if (!Managing || PackSongs.Any(c => c.Uid == song.Uid)) return;
        AddedTrack = song;
        PackSongs.Add(song);
        RefreshSongActions();
        CloseSearch();
    }

    private void RefreshSongActions()
    {
        UpdateDirty();
        OnPropertyChanged(nameof(TrackMinimum));
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
        RemoveSongCommand.NotifyCanExecuteChanged();
    }

    private bool CanMoveUp(TimingZoneChart? song) => song != null && PackSongs.Count > 1 && PackSongs[0] != song;
    private bool CanMoveDown(TimingZoneChart? song) => song != null && PackSongs.Count > 1 && PackSongs[^1] != song;
    private bool CanRemoveSong() => PackSongs.Count > 1;

    [RelayCommand(CanExecute = nameof(CanRemoveSong))] private void RemoveSong(TimingZoneChart song)
    {
        if (PackSongs.Count <= 1) { Status = PackText("Limit"); return; }
        if (Managing && PackSongs.Remove(song)) RefreshSongActions();
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))] private void MoveUp(TimingZoneChart song) => MoveSong(song, -1);
    [RelayCommand(CanExecute = nameof(CanMoveDown))] private void MoveDown(TimingZoneChart song) => MoveSong(song, 1);
    private void MoveSong(TimingZoneChart song, int direction)
    {
        int i = PackSongs.IndexOf(song);
        if (!Managing || i < 0 || i + direction < 0 || i + direction >= PackSongs.Count) return;
        PackSongs.Move(i, i + direction);
        RefreshSongActions();
    }

    internal async Task ChooseArtAsync(Stream source)
    {
        var pack = ActivePack;
        if (!Managing || pack == null) return;
        try
        {
            var bytes = await TimingZoneService.PreparePackCoverAsync(source);
            if (pack != ActivePack || !Managing || _disposed) return;
            PendingImage?.Dispose();
            PendingImage = new Bitmap(new MemoryStream(bytes));
            _art = bytes;
            Dirty = true;
            Status = PackText("ArtworkStaged");
        }
        catch (Exception) { Status = PackText("Invalid"); }
    }

    [RelayCommand]
    private Task SavePackAsync() => RunAsync(async () =>
    {
        if (LoadingTracks || TracksFailed || TrackEditor != null || !Dirty || !Managing || Public || ActivePack is not { Version: { Length: 64 } version } pack ||
            !Login.Ready || _editSession != TimingUploadPage.SessionVersion)
            throw new InvalidOperationException(PackText("SaveFailed"));
        var description = PackDescription == pack.Description ? null : PackDescription.Trim();
        if (description != null && description.EnumerateRunes().Count() > 50)
            throw new InvalidOperationException(PackText("TooLong"));
        if (PackSongs.Count < 4 && !_original.SequenceEqual(PackSongs))
            throw new InvalidOperationException(PackText("Limit"));
        SearchTrackCommand.Cancel();
        var pending = await TimingZoneService.SavePackAsync(pack.Uid, version, PackSongs.Select(c => c.Uid).ToArray(),
            _art, ReplaceSeries && _art != null, description, _life.Token);
        if (_editSession != TimingUploadPage.SessionVersion || !PacksSelected || pack != ActivePack) return;
        if (pending)
        {
            ResetPack();
            ShowPackHistory = true;
            await ReadPacksAsync(pack.Uid);
            Status = PackText("PendingEdit");
            return;
        }
        Dirty = false;
        await ReadPacksAsync(pack.Uid);
        Status = PackText("Saved");
    });
}
