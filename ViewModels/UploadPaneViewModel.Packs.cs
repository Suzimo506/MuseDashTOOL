using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;
using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;

namespace MdModManager.ViewModels;

public sealed partial class UploadPaneViewModel
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsChart))] private bool _isPack;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSendPack), nameof(TitleMeter))] private string _packTitle = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSendPack), nameof(PackMeter))] private string _packIntro = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSendPack), nameof(HasDraftCover))] private Bitmap? _draftCover;
    [ObservableProperty] private string _packQuery = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowingMatches), nameof(PackRows))]
    private IReadOnlyList<TimingZoneChart>? _matches;
    private byte[]? _packImage;
    private readonly ObservableCollection<TimingZoneChart> _chosen = [];
    public bool HasDraftCover => DraftCover != null;
    public string TitleMeter => $"{PackTitle.EnumerateRunes().Count()} / 50";
    public string PackMeter => $"{PackIntro.EnumerateRunes().Count()} / 50";
    public bool ShowingMatches => Matches != null;
    public IEnumerable<TimingZoneChart> PackRows => Matches ?? _chosen;
    public bool EmptyPack => _chosen.Count == 0 && !ShowingMatches;
    public string TrackMeter => string.Format(I18nService.Instance["Zone_TrackCount"], _chosen.Count);
    public bool CanSendPack => DraftCover != null && _chosen.Count is >= 4 and <= 200 &&
        PackTitle.Trim().EnumerateRunes().Count() is > 0 and <= 50 && PackIntro.Trim().EnumerateRunes().Count() <= 50;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanPick))] private UploadPaneViewModel? _trackEditor;
    private Action<TimingZoneChart?, string?>? EndTrack { get; init; }
    public string? TargetPack { get; init; }
    public bool AddingTrack => EndTrack != null;
    public bool StandaloneUpload => !AddingTrack && !UpdatingMod;

    private string? _initialTrack;

    internal static UploadPaneViewModel ForPack(string title, Action<TimingZoneChart?, string?> finish,
        AvatarRef? portrait, string? file = null) => new()
    {
        TargetPack = string.IsNullOrWhiteSpace(title) ? I18nService.Instance["Pack_New"] : title,
        EndTrack = finish, PublicPortrait = portrait, _initialTrack = file
    };

    [RelayCommand]
    private void BackToPack()
    {
        if (!Busy) EndTrack?.Invoke(null, null);
    }

    internal TimingZoneChart? AddedTrack { get; set; }

    [RelayCommand]
    private void UploadTrack()
    {
        if (_disposed || !CanPick || !IsPack || TrackEditor != null || _session != TimingUploadPage.SessionVersion) return;
        if (_chosen.Count >= 200) { AccountStatus = I18nService.Instance["Pack_Limit"]; return; }
        var session = _session;
        TrackEditor = ForPack(PackTitle.Trim(), (song, message) =>
        {
            TrackEditor?.Dispose();
            TrackEditor = null;
            if (_disposed || !IsPack || session != TimingUploadPage.SessionVersion) return;
            if (song != null && _chosen.All(c => c.Uid != song.Uid))
            {
                AddedTrack = song;
                _chosen.Add(song);
                DoneSearching();
            }
            if (message != null) AccountStatus = message;
        }, PublicPortrait);
    }

    private async Task FinishTrackAsync(JsonElement result)
    {
        if (_disposed || _initialSession != TimingUploadPage.SessionVersion) return;
        if (!result.TryGetProperty("chartUid", out var number) || !number.TryGetInt64(out var uid) || uid <= 0 ||
            !result.TryGetProperty("id", out var key) || key.GetString() is not { Length: 64 } id)
        {
            EndTrack?.Invoke(null, PublishStatus + " " + I18nService.Instance["Pack_Manual"]);
            return;
        }
        var title = result.GetProperty("title").GetString() ?? Song;
        // The upload receipt identifies the chart even if the search index has not caught up yet.
        TimingZoneChart? song = null;
        using var lookup = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        lookup.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var page = await TimingZoneService.FetchAsync(1, $"#{uid}", lookup.Token);
            song = page.Charts.FirstOrDefault(c => c.Uid == uid && c.Id == id);
        }
        catch (Exception) { /* Keep the published chart in the draft on a failed lookup. */ }
        if (_disposed || _initialSession != TimingUploadPage.SessionVersion) return;
        song ??= new TimingZoneChart { Id = id, Uid = uid, Title = title, CustomCoverUrl = TimingZoneService.CoverUrl(id), Uploader = Identity };
        EndTrack?.Invoke(song, string.Format(I18nService.Instance["Pack_Added"], title, uid));
    }

    private void ClearPackDraft()
    {
        TrackEditor?.Dispose();
        TrackEditor = null;
        DraftCover?.Dispose();
        DraftCover = null;
        _packImage = null;
        PackTitle = PackIntro = "";
        AddedTrack = null;
        _chosen.Clear();
        DoneSearching();
    }

    private async Task ReadPackCoverAsync(string? path)
    {
        var session = TimingUploadPage.SessionVersion;
        try
        {
            using var input = File.OpenRead(path ?? "");
            var image = await TimingZoneService.PreparePackCoverAsync(input);
            if (_disposed || !IsPack || !Ready || session != TimingUploadPage.SessionVersion) return;
            var preview = new Bitmap(new MemoryStream(image));
            DraftCover?.Dispose();
            _packImage = image;
            DraftCover = preview;
        }
        catch (Exception) { AccountStatus = I18nService.Instance["Pack_Invalid"]; }
    }

    [RelayCommand]
    private Task FindSongAsync() => RunAsync(async () =>
    {
        if (!Ready || !IsPack) return;
        var q = PackQuery.Trim();
        if (q.Length == 0) { DoneSearching(); return; }
        if (q.All(char.IsAsciiDigit)) q = "#" + q;
        var session = TimingUploadPage.SessionVersion;
        var result = await TimingZoneService.FetchAsync(1, q, _lifetime.Token);
        if (_disposed || !Ready || session != TimingUploadPage.SessionVersion) return;
        var found = result.Charts.Where(t => t.Uid > 0 && _chosen.All(c => c.Uid != t.Uid)).ToList();
        Matches = found.Count == 0 ? null : found;
        OnPropertyChanged(nameof(EmptyPack));
        if (Matches == null) AccountStatus = I18nService.Instance["Pack_NoMatches"];
    });

    [RelayCommand]
    private void DoneSearching()
    {
        PackQuery = AccountStatus = "";
        Matches = null;
        OnPropertyChanged(nameof(EmptyPack));
        OnPropertyChanged(nameof(CanSendPack));
        OnPropertyChanged(nameof(TrackMeter));
    }

    [RelayCommand]
    private void IncludeSong(TimingZoneChart chart)
    {
        if (_chosen.Count >= 200) { AccountStatus = I18nService.Instance["Pack_Limit"]; return; }
        if (!IsPack || !CanPick || Matches?.Contains(chart) != true || _chosen.Any(c => c.Uid == chart.Uid)) return;
        AddedTrack = chart;
        _chosen.Add(chart);
        DoneSearching();
    }

    [RelayCommand] private void ExcludeSong(TimingZoneChart chart)
    {
        if (CanPick && _chosen.Remove(chart)) DoneSearching();
    }

    [RelayCommand] private void Earlier(TimingZoneChart chart) => Reorder(chart,-1);
    [RelayCommand] private void Later(TimingZoneChart chart) => Reorder(chart,1);
    private void Reorder(TimingZoneChart chart,int offset)
    {
        int index = _chosen.IndexOf(chart);
        if (CanPick && index >= 0 && index+offset >= 0 && index+offset < _chosen.Count)
            _chosen.Move(index,index+offset);
    }

    [RelayCommand]
    private Task SendPackAsync() => RunAsync(async () =>
    {
        if (!IsPack || !Ready || !CanSendPack || _session != TimingUploadPage.SessionVersion) return;
        var session = _session;
        await TimingZoneService.SavePackAsync(0,null,_chosen.Select(c => c.Uid).ToArray(),_packImage,
            false,PackIntro.Trim(),_lifetime.Token,PackTitle.Trim());
        if (_disposed || session != TimingUploadPage.SessionVersion) return;
        ClearPackDraft();
        AccountStatus = I18nService.Instance["Pack_Pending"];
    });
}
