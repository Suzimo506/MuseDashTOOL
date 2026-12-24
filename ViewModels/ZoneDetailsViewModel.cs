using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;

namespace MdModManager.ViewModels;

internal sealed record RankLine(int Position, string Player, string Points, string Accuracy, AvatarRef? Portrait);
internal sealed record ZoneLevel(MdmcSheet Sheet, string Caption)
{
    public bool HasCommunity => Sheet.ChartHash is { Length: 32 } hash &&
        hash.All(char.IsAsciiHexDigit) && hash.Any(c => c != '0');
}

internal sealed partial class ZoneDetailsViewModel : ObservableObject, IAsyncDisposable
{
    private readonly CancellationTokenSource _life = new();
    private CancellationTokenSource? _load;
    private readonly Dictionary<int, string> _drafts = new();
    private static string L(string key) => I18nService.Instance["Detail_" + key];
    public TimingZoneChart Chart { get; }
    public ZoneLevel[] Levels { get; }
    public bool HasLevels => Levels.Length > 0;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Chart.Description);
    public bool HasRhythmInfo => !string.IsNullOrWhiteSpace(Chart.Bpm) || Chart.DisplayFeatures.HasTalk || Chart.DisplayFeatures.HasVideo;
    public ChartTag[] Tags { get; }
    public bool HasUploader => !string.IsNullOrWhiteSpace(Chart.Uploader);
    public string UploaderInitial => !HasUploader ? "" :
        System.Globalization.StringInfo.GetNextTextElement(Chart.Uploader.Trim());
    public bool CanListen => Chart.HasPreview && Chart.TransfersEnabled;
    [ObservableProperty] private ZoneLevel? _level;
    [ObservableProperty] private RankLine[] _scores = [];
    [ObservableProperty] private TimingZoneService.CommunityComment[] _comments = [];
    [ObservableProperty] private string _sendStatus = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSend))] private bool _sending;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ReplyLabel))] private TimingZoneService.CommunityComment? _replyTo;
    public string ReplyLabel => ReplyTo == null ? "" : string.Format(L("ReplyTo"), ReplyTo.Author);
    public bool CanSend => !Sending && _load == null && Level?.HasCommunity == true && Chart.CommunityEnabled && !string.IsNullOrWhiteSpace(Draft);
    [ObservableProperty] private string _rankStatus = "";
    [ObservableProperty] private string _commentStatus = "";
    [ObservableProperty] private string _transferError = "";

    public ZoneDetailsViewModel(TimingZoneChart chart)
    {
        Chart = chart;
        Tags = ChartTags.For(chart);
        var sheets = chart.Sheets.Where(s => s.Slot is >= 1 and <= 5 && s.HasDifficulty).OrderBy(s => s.Slot).ToArray();
        Levels = sheets.Select(s =>
        {
            var caption = Caption(s);
            if (sheets.Any(other => other != s && Caption(other) == caption))
                caption += $" · {s.Slot}";
            return new ZoneLevel(s, caption);
        }).ToArray();
    }

    private static string Caption(MdmcSheet sheet)
    {
        // 有独立 map 文件的 MV 等文字是作者填写的难度名，并非占位编号。
        var label = sheet.Difficulty.Trim();
        return char.IsDigit(label[0]) ? $"Lv.{label}" : label;
    }

    public void Start(int slot = 0)
    {
        Level = Levels.FirstOrDefault(l => l.Sheet.Slot == slot) ?? Levels.FirstOrDefault(l => l.HasCommunity) ?? Levels.FirstOrDefault();
        if (Level == null) CommentStatus = RankStatus = L("Missing");
    }

    public string Draft
    {
        get => _drafts.GetValueOrDefault(Level?.Sheet.Slot ?? 0, "");
        set
        {
            if (Draft == value) return;
            _drafts[Level?.Sheet.Slot ?? 0] = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanSend));
            SendStatus = "";
        }
    }

    partial void OnLevelChanged(ZoneLevel? value)
    {
        OnPropertyChanged(nameof(Draft));
        OnPropertyChanged(nameof(CanSend));
        ReplyTo = null;
        SendStatus = "";
        _ = LoadCommunityAsync(value);
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadCommunityAsync(Level);

    [RelayCommand]
    private void CancelReply() => ReplyTo = null;

    [RelayCommand]
    private async Task SendAsync()
    {
        if (!CanSend || Level is not { } level) return;
        var game = MuseDashAccountService.ReadRegistryAccountInfo()?.Uid?.ToLowerInvariant();
        if (!TimingUploadPage.GameBound || game is not { Length: 32 })
        {
            SendStatus = I18nService.Instance["Social_Login"];
            return;
        }
        var slot = level.Sheet.Slot;
        var draft = Draft;
        var parent = ReplyTo?.Id ?? 0;
        Sending = true;
        SendStatus = "";
        try
        {
            var saved = await TimingUploadPage.SocialAsync<TimingZoneService.CommunityComment>(new
            {
                social = "comment", game, chart = Chart.Id, slot, hash = level.Sheet.ChartHash!.ToLowerInvariant(),
                utf8 = System.Text.Encoding.UTF8.GetBytes(draft.Trim()), parent
            }, _life.Token);
            if (_life.IsCancellationRequested) return;
            if (saved.Id == 0) throw new InvalidDataException();
            if (_drafts.GetValueOrDefault(slot) == draft) _drafts.Remove(slot);
            if (level != Level) return;
            OnPropertyChanged(nameof(Draft));
            ReplyTo = null;
            if (_load != null)
            {
                await LoadCommunityAsync(level);
                return;
            }
            saved.SetPortrait(Chart.Id, slot);
            var rows = Comments.Where(c => c.Id != saved.Id).ToList();
            rows.Insert(parent == 0 ? 0 : rows.FindIndex(c => c.Id == parent) + 1, saved);
            Comments = rows.ToArray();
            CommentStatus = "";
        }
        catch (Exception ex)
        {
            if (!_life.IsCancellationRequested && level == Level)
                SendStatus = ex is InvalidOperationException ? ex.Message : L("SendFailed");
        }
        finally { Sending = false; }
    }

    private async Task LoadCommunityAsync(ZoneLevel? level)
    {
        if (_life.IsCancellationRequested) return;
        _load?.Cancel();
        _load = null;
        Scores = [];
        Comments = [];
        if (level is not { HasCommunity: true } || !Chart.CommunityEnabled)
        {
            CommentStatus = RankStatus = L(level is { HasCommunity: true } ? "Unavailable" : "Missing");
            return;
        }

        using var request = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        _load = request;
        OnPropertyChanged(nameof(CanSend));
        CommentStatus = RankStatus = L("Loading");
        try
        {
            await Task.Delay(120, request.Token);
            request.CancelAfter(TimeSpan.FromSeconds(10));
            var data = await TimingZoneService.FetchCommunityAsync(Chart.Id, level.Sheet, request.Token);
            if (_load != request || _life.IsCancellationRequested) return;
            Scores = data.Scores.Select((r, i) => new RankLine(i + 1, r.PlayerName,
                r.Score.ToString("N0"), $"{r.Accuracy / 100.0:F2}%",
                Chart.UseLocalAvatars ? null : new AvatarRef(Chart.Id, level.Sheet.Slot, r.Avatar))).ToArray();
            if (Chart.UseLocalAvatars)
                foreach (var comment in data.Comments.Where(c => !c.Linked)) comment.Portrait = null;
            Comments = data.Comments;
            RankStatus = data.ScoresPending ? L("Offline") : Scores.Length == 0 ? L("NoRank") : "";
            CommentStatus = Comments.Length == 0 ? L("NoComment") : "";
        }
        catch (Exception)
        {
            if (_load != request || _life.IsCancellationRequested) return;
            RankStatus = L("Offline");
            CommentStatus = L("CommentFailed");
        }
        finally
        {
            if (_load == request)
            {
                _load = null;
                OnPropertyChanged(nameof(CanSend));
            }
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task PreviewAsync()
    {
        if (CanListen) await Ioc.Default.GetRequiredService<ChartDownloadViewModel>().TogglePreviewCommand.ExecuteAsync(Chart);
    }

    [RelayCommand]
    private async Task DownloadAsync()
    {
        TransferError = "";
        try
        {
            if (Chart.TransfersEnabled)
                await Ioc.Default.GetRequiredService<IDownloadManagerService>().EnqueueDownloadAsync(Chart, ct: _life.Token);
        }
        catch (OperationCanceledException) when (_life.IsCancellationRequested) { }
        catch (Exception e) { TransferError = e.Message; }
    }

    public ValueTask DisposeAsync()
    {
        _life.Cancel();
        if (Chart.IsPlaying) Ioc.Default.GetRequiredService<ChartDownloadViewModel>().StopPlayback();
        _life.Dispose();
        return ValueTask.CompletedTask;
    }
}
