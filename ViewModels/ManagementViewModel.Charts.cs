using System.Text.Json;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;

namespace MdModManager.ViewModels;

public sealed class ManagedChartDetails
{
    public TimingZoneChart Chart { get; }
    public string Bpm => string.IsNullOrWhiteSpace(Chart.Bpm) ? "—" : Chart.Bpm;
    public Bitmap? Cover { get; }
    public string Uploader { get; }
    public string[] Tags { get; }
    public DraftDifficulty[] Levels { get; }

    internal ManagedChartDetails(ManagementRow row, TimingZoneChart chart, byte[]? cover)
    {
        Chart = chart;
        Uploader = string.IsNullOrEmpty(row.Owner) ? chart.Uploader : $"{chart.Uploader}  ·  UID {row.Owner}";
        var scenes = DraftScene.Choices();
        Levels = chart.Sheets.Where(s => s.HasDifficulty && (s.Slot > 0 || ChartFeatures.Marker(s.Difficulty) == default))
            .OrderBy(s => s.Slot)
            .Select(s => new DraftDifficulty(s.Slot > 0 ? $"Map {s.Slot}" : "",
                char.IsDigit(s.Difficulty.Trim()[0]) ? $"Lv. {s.Difficulty.Trim()}" : s.Difficulty,
                !string.IsNullOrWhiteSpace(s.Charter) ? s.Charter : string.IsNullOrWhiteSpace(chart.Charter) ? "—" : chart.Charter,
                scenes.FirstOrDefault(scene => scene.Id == s.Scene)?.Name ?? s.Scene ?? "—")).ToArray();
        var tags = new List<string>();
        var language = I18nService.Instance;
        if (chart.Features.HasTiming) tags.Add(language["Tag_Timing"]);
        if (chart.Features.HasVideo) tags.Add(language["Tag_Video"]);
        if (chart.Features.HasTalk) tags.Add(language["Tag_Talk"]);
        Tags = tags.Concat(ChartTags.For(chart).Select(t => t.Label)).Distinct().ToArray();
        if (cover is { Length: > 0 and <= 300000 })
        {
            using var stream = new MemoryStream(cover);
            try { Cover = new Bitmap(stream); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException)
            {
                RuntimeLog.Write("ManagementCover", ex.GetType().Name);
            }
        }
    }
}

public sealed record ManagedPackTrack(long Uid, string Title, string Charter, bool Visible);

public sealed record ManagedReplayDetails(string Id, ReplayInfo Replay, string Uploaded)
{
    public string Difficulty => $"{Replay.DifficultyLabel}  ·  Lv. {Replay.Level}";
    public string Song => string.Join("  ·  ", new[] { Replay.Composer, Replay.SheetCredit }
        .Where(s => !string.IsNullOrWhiteSpace(s)));
    public string ChartUid => Replay.Card?.ChartUid ?? "";

    internal static ManagedReplayDetails Read(ManagementRow row, JsonElement data)
    {
        if (data.GetProperty("id").GetString() != row.Id || data.GetProperty("owner").GetString() != row.Owner)
            throw new InvalidDataException();
        var card = data.GetProperty("card").Deserialize<ReplayCardInfo>(JsonSerializerOptions.Web)
            ?? throw new InvalidDataException();
        var replay = new ReplayInfo
        {
            Card = card, FilePath = row.Title, FileSize = data.GetProperty("size").GetInt64(),
            Uploader = data.GetProperty("uploader").GetString() ?? "",
            DownloadCount = data.GetProperty("downloadCount").GetInt64()
        };
        var uploaded = DateTimeOffset.FromUnixTimeSeconds(data.GetProperty("created").GetInt64());
        return new(row.Id, replay, uploaded.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
    }
}

public sealed record ManagedPackDetails(long PackUid, string Title, string? Description, string? Series,
    string Maintainer, bool Visible, long Size, ManagedPackTrack[] Tracks, string? Artwork = null,
    string? SeriesArtwork = null, string? CoverId = null)
{
    public string? CoverUrl => Artwork ?? SeriesArtwork ??
        (CoverId is { Length: 64 } id && id.All(char.IsAsciiHexDigit) ? TimingZoneService.CoverUrl(id) : null);
    public string Number => PackUid > 0 ? $"#{PackUid}" : ManagementViewModel.L("packNew");
    public Bitmap? ReviewCover { get; init; }
    public string? ReviewList { get; init; }
    public string Stats => ReviewList != null ? ManagementViewModel.L("pending") :
        string.Format(I18nService.Instance["Zone_TrackCount"], Tracks.Length) + $"  ·  {Size / 1048576d:0.##} MiB";
}

public sealed partial class ManagementViewModel
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ReplayDrawer))] private ManagementRow? _chartRow;
    public bool ReplayDrawer => Replays || ChartRow?.IsReplayReport == true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(WaitingDetails))] private ManagedChartDetails? _chartDetails;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(WaitingDetails))] private ManagedPackDetails? _packDetails;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(WaitingDetails))] private ManagedReplayDetails? _replayDetails;
    public bool WaitingDetails => ChartDetails == null && PackDetails == null && ReplayDetails == null;
    [ObservableProperty] private bool _chartFailed;

    internal Task ViewReportAsync(ManagementRow row, Action<TimingZoneChart> show)
    {
        if (!Reports || !CanModerate || row.Ref <= 0 || !Items.Any(item => item.Row == row))
            return Task.CompletedTask;
        if (row.IsReplayReport || row.State == "hidden") return ShowChartCommand.ExecuteAsync(row);
        return RunAsync(async ct =>
        {
            var chart = await TimingZoneService.MessageChartAsync(row.Id, ct);
            ct.ThrowIfCancellationRequested();
            CheckSession();
            if (Reports && chart.Id == row.Id && Items.Any(item => item.Row == row)) show(chart);
        });
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ShowChartAsync(ManagementRow row, CancellationToken ct)
    {
        var hiddenReport = Reports && CanModerate && row.Ref > 0 && (row.State == "hidden" || row.IsReplayReport);
        if (_disposed || Busy || !(CanShowDetails || hiddenReport) || !WaitingDetails ||
            (ChartRow != null && !ChartFailed) || !Items.Any(entry => entry.Row == row)) return;
        ChartRow = row;
        ChartFailed = false;
        try
        {
            CheckSession();
            if (ReplayDrawer)
            {
                var data = await TimingZoneService.CommunityAsync(new {
                    manage = row.IsReplayReport ? "reportedReplay" : "replayDetails", id = row.Id, owner = row.Owner, @ref = row.Ref
                }, ct);
                ct.ThrowIfCancellationRequested();
                CheckSession();
                if (ReplayDrawer && ChartRow == row) ReplayDetails = ManagedReplayDetails.Read(row, data);
                return;
            }
            if (PackReviews)
            {
                PackDetails = new ManagedPackDetails(row.PackId, row.Title, row.PackDescription, null,
                    row.PackSubmitter ?? "", false, 0, []) { ReviewCover = row.Cover, ReviewList = row.Detail };
                return;
            }
            if (LivePacks || HiddenPacks)
            {
                var data = await TimingZoneService.CommunityAsync(new { manage = "packDetails", id = row.Id }, ct);
                ct.ThrowIfCancellationRequested();
                CheckSession();
                var pack = data.Deserialize<ManagedPackDetails>(JsonSerializerOptions.Web);
                if (pack?.Tracks == null || pack.PackUid.ToString() != row.Id || pack.Visible != LivePacks)
                    throw new InvalidDataException();
                PackDetails = pack;
                return;
            }
            TimingZoneChart chart;
            byte[]? cover = null;
            if (row.State == "hidden")
            {
                var result = await TimingZoneService.CommunityAsync(new {
                    manage = hiddenReport ? "reportedHiddenChart" : "hiddenChart", id = row.Id, @ref = row.Ref
                }, ct);
                chart = result.GetProperty("chart").Deserialize<TimingZoneChart>(JsonSerializerOptions.Web)
                    ?? throw new InvalidDataException();
                if (result.TryGetProperty("cover", out var image) && image.ValueKind == JsonValueKind.String)
                    cover = image.GetBytesFromBase64();
            }
            else chart = await TimingZoneService.MessageChartAsync(row.Id, ct);
            ct.ThrowIfCancellationRequested();
            CheckSession();
            if (chart.Id != row.Id) throw new InvalidDataException();
            ChartDetails = new ManagedChartDetails(row, chart, cover);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!ct.IsCancellationRequested) ChartFailed = true;
        }
    }

    [RelayCommand]
    private void CloseChart()
    {
        ShowChartCommand.Cancel();
        ChartRow = null;
        var details = ChartDetails;
        ChartDetails = null;
        PackDetails = null;
        ReplayDetails = null;
        details?.Cover?.Dispose();
        ChartFailed = false;
    }
}
