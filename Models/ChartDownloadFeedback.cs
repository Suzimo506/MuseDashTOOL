using CommunityToolkit.Mvvm.ComponentModel;
using MdModManager.Services;

namespace MdModManager.Models;

public sealed partial class ChartDownloadFeedback : ObservableObject
{
    // Different pages can hold different chart objects for the same queue entry.
    private static readonly Dictionary<string, WeakReference<ChartDownloadFeedback>> ById = new();
    private static int _created;

    internal static ChartDownloadFeedback For(string id)
    {
        if (string.IsNullOrEmpty(id)) return new();
        lock (ById)
        {
            if (ById.TryGetValue(id, out var weak) && weak.TryGetTarget(out var current)) return current;
            if (++_created % 128 == 0)
                foreach (var pair in ById)
                    if (!pair.Value.TryGetTarget(out _)) ById.Remove(pair.Key);
            var feedback = new ChartDownloadFeedback();
            ById[id] = new(feedback);
            return feedback;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Busy), nameof(Spinning), nameof(Label), nameof(Icon))]
    private DownloadStatus? _status;

    public bool Busy => Status is DownloadStatus.Waiting or DownloadStatus.Downloading or DownloadStatus.Paused;
    public bool Spinning => Status == DownloadStatus.Downloading;
    public string Label => I18nService.Instance[Status switch
    {
        DownloadStatus.Waiting => "Download_ButtonWaiting",
        DownloadStatus.Downloading => "Download_ButtonActive",
        DownloadStatus.Paused => "Download_ButtonPaused",
        DownloadStatus.Completed => "Download_ButtonDone",
        DownloadStatus.Error => "Download_ButtonRetry",
        _ => "Str_171"
    }];

    public string Icon => Status switch
    {
        DownloadStatus.Waiting => "F0 M9 0A9 9 0 1 0 9 18A9 9 0 1 0 9 0ZM9 2A7 7 0 1 0 9 16A7 7 0 1 0 9 2ZM8 4H10V8.5L13.5 11L12.3 12.6L8 9.5Z",
        DownloadStatus.Paused => "M3 1H7V17H3ZM11 1H15V17H11Z",
        DownloadStatus.Completed => "M1 9L3 7L7 11L15 3L17 5L7 15Z",
        DownloadStatus.Error => "M16 2V9H9L11.7 6.3A5 5 0 1 0 13.8 12H16.4A7.5 7.5 0 1 1 13.5 4.5Z",
        _ => "M8 1H10V11L14 7L15.5 8.5L9 15L2.5 8.5L4 7L8 11ZM1 16H17V18H1Z"
    };

    private int _revision;
    partial void OnStatusChanged(DownloadStatus? value)
    {
        var revision = ++_revision;
        if (value == DownloadStatus.Completed) _ = ResetCompletedAsync(revision);
    }

    private async Task ResetCompletedAsync(int revision)
    {
        await Task.Delay(2200);
        if (_revision == revision) Status = null;
    }
}
