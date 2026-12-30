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
    private readonly Dictionary<string, TimingZoneService.CommunityPage> _pages = new(StringComparer.OrdinalIgnoreCase);
    private MdmcSheet? DiscussionSheet => ReplyTo?.Origin ?? Levels.FirstOrDefault(l => l.HasCommunity)?.Sheet;
    private static string L(string key) => I18nService.Instance["Detail_" + key];
    public TimingZoneChart Chart { get; }
    public ZoneLevel[] Levels { get; }
    // Discussion and all actions stay on the published chart. Only rankings follow the selector.
    public string[] RankVersions { get; }
    public bool HasVersions => RankVersions.Length > 1;
    [ObservableProperty] private int _versionIndex;
    [ObservableProperty] private ZoneLevel[] _rankLevels = [];
    private CancellationTokenSource? _historyLoad;
    private TimingZoneService.RevisionBoard[]? _history;
    private int _preferredSlot;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Chart.Description);
    public bool HasRhythmInfo => !string.IsNullOrWhiteSpace(Chart.Bpm) || Chart.DisplayFeatures.HasTalk || Chart.DisplayFeatures.HasVideo;
    public ChartTag[] Tags { get; }
    public bool HasUploader => !string.IsNullOrWhiteSpace(Chart.Uploader);
    public bool HasUploadTime => !Chart.IsLobby && Chart.UploadedAt.HasValue;
    [ObservableProperty] private AvatarRef? _uploaderPortrait;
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
    public bool CanSend => !Sending && _load == null && DiscussionSheet != null && Chart.CanInteract && Chart.CommunityEnabled && !string.IsNullOrWhiteSpace(Draft);
    [ObservableProperty] private string _rankStatus = "";
    [ObservableProperty] private string _commentStatus = "";
    [ObservableProperty] private string _transferError = "";

    public ZoneDetailsViewModel(TimingZoneChart chart)
    {
        Chart = chart;
        Tags = ChartTags.For(chart);
        RankVersions = Enumerable.Range(1,chart.IsLobby ? 1 : Math.Max(1,chart.Revision))
            .Reverse().Select(n => $"v{n}").ToArray();
        Levels = RankLevels = BuildLevels(chart.Sheets);
    }

    private static ZoneLevel[] BuildLevels(IEnumerable<MdmcSheet> source)
    {
        var sheets = source.Where(s => s.Slot is >= 1 and <= 5 && s.HasDifficulty).OrderBy(s => s.Slot).ToArray();
        return sheets.Select(s =>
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
        _ = LoadCommunityAsync();
        if (HasUploader && !Chart.IsLobby) _ = LoadUploaderAsync(_life.Token);
    }

    private async Task LoadUploaderAsync(CancellationToken ct)
    {
        try
        {
            var portrait = await TimingZoneService.UploaderPortraitAsync(Chart.Id, ct);
            if (!ct.IsCancellationRequested) UploaderPortrait = portrait;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { RuntimeLog.Write("UploaderPortrait", e.GetType().Name); }
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSend))] private string _draft = "";
    partial void OnDraftChanged(string value) => SendStatus = "";

    partial void OnLevelChanged(ZoneLevel? value)
    {
        if (value != null) _preferredSlot = value.Sheet.Slot;
        ShowRanking();
    }

    partial void OnVersionIndexChanged(int value)
    {
        if (value >= 0 && value < RankVersions.Length) _ = SwitchVersionAsync();
    }

    private async Task SwitchVersionAsync(bool refresh = false)
    {
        if (_life.IsCancellationRequested) return;
        _historyLoad?.Cancel();
        _historyLoad = null;
        _history = null;
        int slot = _preferredSlot;
        void SelectLevels(ZoneLevel[] levels)
        {
            RankLevels = levels;
            Level = levels.FirstOrDefault(l => l.Sheet.Slot == slot) ?? levels.FirstOrDefault(l => l.HasCommunity)
                ?? levels.FirstOrDefault();
            ShowRanking();
        }
        if (VersionIndex == 0)
        {
            SelectLevels(Levels);
            return;
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        _historyLoad = request;
        RankLevels = [];
        Level = null;
        ShowRanking();
        try
        {
            var boards = await TimingZoneService.FetchRevisionAsync(Chart.Id,Chart.Revision-VersionIndex,request.Token,refresh);
            if (request.IsCancellationRequested) return;
            _history = boards;
            SelectLevels(BuildLevels(boards.Select(b => new MdmcSheet {
                Slot = b.Slot, Difficulty = b.Difficulty, ChartHash = b.ChartHash
            })));
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { RuntimeLog.Write("ChartVersion",ex.GetType().Name); }
        finally
        {
            if (_historyLoad == request)
            {
                _historyLoad = null;
                if (!_life.IsCancellationRequested) ShowRanking();
            }
        }
    }

    [RelayCommand]
    private Task RefreshAsync() => VersionIndex > 0
        ? Task.WhenAll(LoadCommunityAsync(refresh:true), SwitchVersionAsync(refresh:true))
        : LoadCommunityAsync(refresh:true);

    [RelayCommand]
    private void CancelReply() => ReplyTo = null;

    [RelayCommand]
    private async Task SendAsync()
    {
        if (!CanSend || DiscussionSheet is not { } sheet) return;
        var game = MuseDashAccountService.ReadRegistryAccountInfo()?.Uid?.ToLowerInvariant();
        if (!TimingUploadPage.GameBound || game is not { Length: 32 })
        {
            SendStatus = I18nService.Instance["Social_Login"];
            return;
        }
        var slot = sheet.Slot;
        var draft = Draft;
        var parent = ReplyTo?.Id ?? 0;
        Sending = true;
        SendStatus = "";
        try
        {
            var saved = await TimingUploadPage.SocialAsync<TimingZoneService.CommunityComment>(new
            {
                social = "comment", game, chart = Chart.Id, slot, hash = sheet.ChartHash!.ToLowerInvariant(),
                utf8 = System.Text.Encoding.UTF8.GetBytes(draft.Trim()), parent
            }, _life.Token);
            ZoneListCache.Clear(ZoneList.Community);
            if (_life.IsCancellationRequested) return;
            if (saved.Id == 0) throw new InvalidDataException();
            if (Draft == draft) Draft = "";
            ReplyTo = null;
            saved.Attach(Chart, sheet);
            var rows = Comments.Where(c => c.Id != saved.Id).ToList();
            rows.Insert(parent == 0 ? 0 : rows.FindIndex(c => c.Id == parent) + 1, saved);
            Comments = rows.ToArray();
            CommentStatus = "";
        }
        catch (Exception ex)
        {
            if (!_life.IsCancellationRequested)
                SendStatus = ex is InvalidOperationException ? ex.Message : L("SendFailed");
        }
        finally { Sending = false; }
    }

    private void ShowRanking()
    {
        Scores = [];
        if (!Chart.CommunityEnabled) { RankStatus = L("Unavailable"); return; }
        if (VersionIndex > 0 && _history == null)
        {
            RankStatus = L(_historyLoad != null ? "Loading" : "Offline");
            return;
        }
        if (Level is not { HasCommunity: true } level) { RankStatus = L("Missing"); return; }
        int slot = level.Sheet.Slot;
        void Display(TimingZoneService.CommunityScore[] scores, bool pending, int revision)
        {
            Scores = scores.Select((r, i) => new RankLine(i + 1, r.PlayerName,
                r.Score.ToString("N0"), $"{r.Accuracy / 100.0:F2}%",
                new AvatarRef(Chart.Id, slot, r.Avatar) { RankRevision = revision })).ToArray();
            RankStatus = pending ? L("Offline") : Scores.Length == 0 ? L("NoRank") : "";
        }
        if (VersionIndex > 0)
        {
            var board = _history?.FirstOrDefault(b => b.Slot == slot && b.ChartHash == level.Sheet.ChartHash);
            if (board != null) Display(board.Scores,board.ScoresPending,Chart.Revision-VersionIndex);
            else RankStatus = L("Missing");
        }
        else if (_pages.TryGetValue(level.Sheet.ChartHash!, out var page))
            Display(page.Scores,page.ScoresPending,0);
        else RankStatus = L(_load == null ? "Offline" : "Loading");
    }

    private async Task LoadCommunityAsync(bool refresh = false)
    {
        if (_life.IsCancellationRequested || Sending || _load != null) return;
        var sheets = Levels.Where(l => l.HasCommunity).Select(l => l.Sheet)
            .DistinctBy(s => s.ChartHash, StringComparer.OrdinalIgnoreCase).ToArray();
        if (sheets.Length == 0 || !Chart.CommunityEnabled)
        {
            ShowRanking();
            CommentStatus = L(sheets.Length == 0 ? "NoDiscussion" : "Unavailable");
            return;
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        _load = request;
        _pages.Clear();
        ShowRanking();
        OnPropertyChanged(nameof(CanSend));
        if (Comments.Length == 0) CommentStatus = L("Loading");
        try
        {
            await Task.Delay(120, request.Token);
            request.CancelAfter(TimeSpan.FromSeconds(10));
            await Task.WhenAll(sheets.Select(async sheet =>
            {
                try
                {
                    var page = await TimingZoneService.FetchCommunityAsync(Chart, sheet, request.Token,refresh);
                    if (_life.IsCancellationRequested) return;
                    _pages[page.ChartHash] = page;
                    if (Level?.Sheet == sheet) ShowRanking();
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested) { }
                catch (Exception ex) { RuntimeLog.Write("ChartCommunity", ex.GetType().Name); }
            }));
            if (_life.IsCancellationRequested) return;
            // 按原帖合并各难度的历史评论，回复紧随原帖，保留来源供举报和回复使用
            var threads = new List<List<TimingZoneService.CommunityComment>>();
            var seen = new HashSet<uint>();
            foreach (var sheet in sheets)
            {
                if (!_pages.TryGetValue(sheet.ChartHash!, out var page)) continue;
                var byId = new Dictionary<uint,List<TimingZoneService.CommunityComment>>();
                List<TimingZoneService.CommunityComment>? thread = null;
                foreach (var comment in page.Comments)
                {
                    if (comment.Id != 0 && !seen.Add(comment.Id)) continue;
                    if (!comment.Reply) threads.Add(thread = []);
                    else if (comment.ParentId > 0 && !byId.TryGetValue(comment.ParentId, out thread)) continue;
                    if (thread == null) continue;
                    thread.Add(comment);
                    if (comment.Id > 0) byId[comment.Id] = thread;
                }
            }
            var merged = threads.OrderByDescending(t => t[0].Created).SelectMany(t => t).ToArray();
            if (Chart.UseLocalAvatars)
                foreach (var comment in merged.Where(c => !c.Linked)) comment.Portrait = null;
            Comments = merged;
            CommentStatus = Comments.Length > 0 ? "" : L(_pages.Count == sheets.Length ? "NoComment" : "CommentFailed");
        }
        catch (OperationCanceledException) when (_life.IsCancellationRequested) { }
        finally
        {
            _load = null;
            if (!_life.IsCancellationRequested) ShowRanking();
            OnPropertyChanged(nameof(CanSend));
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
