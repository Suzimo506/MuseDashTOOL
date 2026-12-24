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

public sealed partial class ManagementViewModel
{
    [ObservableProperty] private ManagementRow? _chartRow;
    [ObservableProperty] private ManagedChartDetails? _chartDetails;
    [ObservableProperty] private bool _chartFailed;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ShowChartAsync(ManagementRow row, CancellationToken ct)
    {
        if (_disposed || Busy || !Charts || !CanAudit || ChartDetails != null || !Items.Any(entry => entry.Row == row)) return;
        ChartRow = row;
        ChartFailed = false;
        try
        {
            CheckSession();
            TimingZoneChart chart;
            byte[]? cover = null;
            if (row.State == "hidden")
            {
                var result = await TimingZoneService.CommunityAsync(new { manage = "hiddenChart", id = row.Id }, ct);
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
        details?.Cover?.Dispose();
        ChartFailed = false;
    }
}
