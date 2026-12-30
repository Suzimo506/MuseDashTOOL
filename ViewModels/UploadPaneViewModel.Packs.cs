using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;
using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;

namespace MdModManager.ViewModels;

public sealed partial class LocalPackTrack : ObservableObject, IDisposable
{
    public required string Path { get; init; }
    public required string Hash { get; init; }
    public required string Title { get; init; }
    public required string Details { get; init; }
    public required Bitmap Cover { get; init; }
    public string Description { get; set; } = "";
    public Dictionary<int,string[]> Tags { get; set; } = [];
    internal string? StagedId { get; set; }
    [ObservableProperty] private string _number = "";
    [ObservableProperty] private bool _failed;
    public void Dispose() => Cover.Dispose();

    internal static async Task<byte[]> ReadAsync(string path, CancellationToken ct)
    {
        await using var input = File.OpenRead(path);
        if (input.Length is <= 0 or > 52428800) throw new InvalidDataException(I18nService.Instance["Pack_FileLimit"]);
        var bytes = new byte[(int)input.Length];
        await input.ReadExactlyAsync(bytes,ct);
        return bytes;
    }

    internal static string Digest(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));

    internal static LocalPackTrack Inspect(string path, byte[] bytes)
    {
        var preview = UploadPreview.Read(bytes);
        using var original = preview.Cover;
        var levels = string.Join(" / ", preview.Maps.Select(s => s.Level));
        return new()
        {
            Path = path, Hash = Digest(bytes), Title = preview.Song,
            Details = $"{preview.Artist}   ·   Lv. {levels}   ·   {bytes.Length / 1048576d:F1} MB",
            Cover = original.CreateScaledBitmap(new Avalonia.PixelSize(108,108))
        };
    }
}

public sealed partial class UploadPaneViewModel
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsChart))] private bool _isPack;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSendPack), nameof(TitleMeter))] private string _packTitle = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSendPack), nameof(PackMeter))] private string _packIntro = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSendPack), nameof(HasDraftCover))] private Bitmap? _draftCover;
    private byte[]? _packImage;
    public bool HasDraftCover => DraftCover != null;
    public string TitleMeter => $"{PackTitle.EnumerateRunes().Count()} / 50";
    public string PackMeter => $"{PackIntro.EnumerateRunes().Count()} / 50";
    public bool EmptyPack => PackRows.Count == 0;
    public string TrackMeter => string.Format(I18nService.Instance["Zone_TrackCount"], PackRows.Count);
    public bool CanSendPack => DraftCover != null && PackRows.Count is >= 4 and <= 200 &&
        PackTitle.Trim().EnumerateRunes().Count() is > 0 and <= 50 && PackIntro.Trim().EnumerateRunes().Count() <= 50;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanPick))] private UploadPaneViewModel? _trackEditor;
    private Action<TimingZoneChart?, string?>? EndTrack { get; init; }
    public string? TargetPack { get; init; }
    public bool AddingTrack => EndTrack != null;
    public bool StandaloneUpload => !AddingTrack && !EditingMod;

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

    private async Task FinishTrackAsync(JsonElement result, bool reused)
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
        if (song == null)
        {
            song = new TimingZoneChart { Id = id, Uid = uid, Title = title, CustomCoverUrl = TimingZoneService.CoverUrl(id) };
            if (!reused) song.Uploader = Identity;
        }
        EndTrack?.Invoke(song, string.Format(PackString(reused ? "Reused" : "Added"), title, uid));
    }

    private void ClearPackDraft()
    {
        TrackEditor?.Dispose();
        TrackEditor = null;
        DraftCover?.Dispose();
        DraftCover = null;
        _packImage = null;
        PackTitle = PackIntro = "";
        foreach (var track in PackRows) track.Dispose();
        PackRows.Clear();
        RefreshTracks();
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

    public ObservableCollection<LocalPackTrack> PackRows { get; } = [];
    private LocalPackTrack? _draftSong;
    public bool EditingDraft => _draftSong != null;
    private static string PackString(string key) => I18nService.Instance["Pack_" + key];

    [RelayCommand]
    private void EditSong(LocalPackTrack chart)
    {
        if (!CanPick || !IsPack || !PackRows.Contains(chart) || _session != TimingUploadPage.SessionVersion) return;
        var editor = ForPack(PackTitle.Trim(), (_, _) =>
        {
            TrackEditor?.Dispose();
            TrackEditor = null;
        }, PublicPortrait, chart.Path);
        editor._draftSong = chart;
        TrackEditor = editor;
    }

    internal Task ImportTracksAsync(string[] paths) => !IsPack || !CanPick ? Task.CompletedTask : RunAsync(async () =>
    {
        if (paths.Length == 0) return;
        var session = _session;
        var ct = _lifetime.Token;
        int failures = 0;
        string firstError = "";
        foreach (var path in paths)
        {
            if (PackRows.Count >= 200) { AccountStatus = PackString("ImportLimit"); return; }
            if (!Ready || _disposed || session != TimingUploadPage.SessionVersion) return;
            AccountStatus = string.Format(PackString("Reading"),Path.GetFileName(path));
            try
            {
                if (!path.EndsWith(".mdm",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(PackString("FileLimit"));
                var bytes = await LocalPackTrack.ReadAsync(path,ct);
                var track = await Task.Run(() => LocalPackTrack.Inspect(path,bytes),ct);
                if (_disposed || !Ready || session != TimingUploadPage.SessionVersion) { track.Dispose(); return; }
                if (PackRows.Any(t => t.Hash == track.Hash))
                {
                    track.Dispose();
                    throw new InvalidDataException(PackString("Duplicate"));
                }
                PackRows.Add(track);
                RefreshTracks();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (failures++ == 0)
                    firstError = Path.GetFileName(path) + " · " + (ex is InvalidDataException ? ex.Message : PackString("FileLimit"));
            }
        }
        AccountStatus = failures == 0 ? "" : string.Format(PackString("Skipped"),failures,firstError);
    });

    private void RefreshTracks()
    {
        for (int i=0; i<PackRows.Count; i++) PackRows[i].Number = (i+1).ToString("D2");
        OnPropertyChanged(nameof(EmptyPack));
        OnPropertyChanged(nameof(CanSendPack));
        OnPropertyChanged(nameof(TrackMeter));
    }

    [RelayCommand] private void ExcludeSong(LocalPackTrack chart)
    {
        if (!CanPick || !PackRows.Remove(chart)) return;
        chart.Dispose();
        AccountStatus = "";
        RefreshTracks();
    }

    [RelayCommand] private void Earlier(LocalPackTrack chart) => Reorder(chart,-1);
    [RelayCommand] private void Later(LocalPackTrack chart) => Reorder(chart,1);
    private void Reorder(LocalPackTrack chart,int offset)
    {
        int index = PackRows.IndexOf(chart);
        if (!CanPick || index < 0 || index+offset < 0 || index+offset >= PackRows.Count) return;
        PackRows.Move(index,index+offset);
        RefreshTracks();
    }

    [RelayCommand]
    private Task SendPackAsync() => RunAsync(async () =>
    {
        if (!IsPack || !Ready || !CanSendPack || _session != TimingUploadPage.SessionVersion) return;
        var session = _session;
        var ct = _lifetime.Token;
        var tracks = PackRows.ToArray();
        var title = PackTitle.Trim();
        var intro = PackIntro.Trim();
        var cover = _packImage!;
        await EnsureAvailableAsync();
        var imports = new List<object>();
        var keys = new HashSet<string>();
        foreach (var track in tracks) track.Failed = false;
        AccountStatus = PackString("Checking");
        var existing = await TimingZoneService.FindPackTracksAsync(tracks.Select(t => t.Hash).ToArray(),session,ct);
        foreach (var track in tracks)
        {
            ct.ThrowIfCancellationRequested();
            AccountStatus = string.Format(PackString("Progress"),imports.Count+1,tracks.Length,track.Title);
            try
            {
                if (track.StagedId == null)
                {
                    var bytes = await LocalPackTrack.ReadAsync(track.Path,ct);
                    if (await Task.Run(() => LocalPackTrack.Digest(bytes),ct) != track.Hash)
                        throw new InvalidDataException(PackString("Changed"));
                    track.StagedId = existing.ContainsKey(track.Hash) ? track.Hash
                        : await TimingUploadPage.StagePackTrackAsync(bytes,track.Hash,session,ct);
                }
                if (!keys.Add(track.StagedId)) throw new InvalidDataException(PackString("Duplicate"));
                imports.Add(new { id=track.StagedId, description=track.Description, tags=track.Tags });
            }
            catch (Exception ex) when (!_disposed && session == TimingUploadPage.SessionVersion)
            {
                track.Failed = true;
                var reason = ex is InvalidDataException or InvalidOperationException ? ex.Message : PackString("RetryTrack");
                throw new InvalidOperationException($"{track.Number} · {track.Title} — {reason}",ex);
            }
        }
        AccountStatus = PackString("Finalizing");
        int reused;
        bool published;
        try { (reused,published) = await TimingZoneService.SubmitPackAsync(title,intro,cover,imports,session,ct); }
        catch (InvalidOperationException)
        {
            foreach (var track in tracks) track.StagedId = null;
            throw;
        }
        if (_disposed || session != TimingUploadPage.SessionVersion) return;
        ClearPackDraft();
        AccountStatus = string.Format(PackString(published ? "PublishedDirectly" : "Pending"),tracks.Length,reused,tracks.Length-reused);
    });
}
