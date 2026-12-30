using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.ComponentModel;
using MdModManager.Models;
using MdModManager.Services;
using MdModManager.Views;

namespace MdModManager.ViewModels;

internal sealed record Relationship(bool Self, bool Active, int Following, int Followers);
public sealed record SocialPerson(string Ref, string Name, bool Active, bool Fan, string? Chart, string? Profile = null, string? Portrait = null)
{
    public string Initial => SocialViewModel.Initial(Name);
    public bool CanOpen => Chart != null || Profile is { Length: 32 };
    public AvatarRef? Face => Profile is { Length: 32 } ? new AvatarRef(Profile,0,Portrait) : null;
    public string Action => SocialViewModel.L(Active ? Fan ? "Mutual" : "Followed" : Fan ? "FollowBack" : "Follow");
}

public sealed record SocialNotice(string Kind, string Name, string Title, string? Text, long Created, string? Chart, int Slot, bool Unread,
    string? Resource = null, string? Profile = null, string? Portrait = null, string? Role = null,
    string? Outcome = null, uint CommentId = 0, long Report = 0, long Seq = 0) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool Unread { get; private set; } = Unread;
    internal string ReadKey => $"{Kind}:{Seq}";
    internal void MarkRead()
    {
        Unread = false;
        PropertyChanged?.Invoke(this, new(nameof(Unread)));
        PropertyChanged?.Invoke(this, new(nameof(CanOpen)));
    }

    public string Initial => SocialViewModel.Initial(Name);
    public string Date => DateTimeOffset.FromUnixTimeSeconds(Created).ToLocalTime().ToString("MM-dd  HH:mm");
    public bool IsFollow => Kind is "Follow" or "follow";
    public bool IsRole => Kind is "roleGranted" or "roleRevoked";
    public bool IsSingleLine => IsFollow || IsRole;
    public string Heading => Kind == "reviewApproved" ? SocialViewModel.L("approved_" + Resource)
        : Kind == "reviewReturn" ? SocialViewModel.L("returned_" + Resource)
        : Kind == "reportResult" ? SocialViewModel.L(Resource == "replay" ? "replayResult" : CommentId > 0 ? "commentResult" : "chartResult") + $"  #{Report}"
        : IsFollow ? string.Format(SocialViewModel.L("NewFollower"), Name)
        : IsRole ? string.Format(SocialViewModel.L(Kind), I18nService.Instance["Manage_" + Role])
        : Name;
    public AvatarRef? Face => Profile is { Length: 32 } ? new AvatarRef(Profile, 0, Portrait) : null;
    public string Summary => IsSingleLine ? ""
        : Kind is "reviewReturn" or "reviewApproved" ? Title
        : Kind == "reportResult" ? SocialViewModel.L(Resource == "replay" && Outcome == "hide" ? "result_hideReplay" : "result_" + Outcome) + "  ·  " + Title +
            (CommentId > 0 ? $"  ·  #{CommentId}" : "")
        : SocialViewModel.L(Kind == "transfer" ? "transfer_" + Resource : Kind) + "  " + Title;
    public bool CanOpen => Unread || (IsFollow ? Profile is { Length: 32 } : Chart is { Length: 64 });
    public bool HasText => !string.IsNullOrWhiteSpace(Text);
}

internal sealed record SocialResult(int Page, int Pages, int Following, int Followers, int Unread, long[]? Latest,
    SocialPerson[]? People, SocialNotice[]? Messages, bool SeenApplied = false, bool Cleared = false);

public sealed partial class SocialViewModel : ObservableObject
{
    private CancellationTokenSource? _panel;
    private CreatorViewModel? _owner;
    private int _page, _pages;
    private int _sessionVersion, _badgeRevision;
    private long[]? _latest;
    private InboxReads? _reads;
    private InboxReads Reads => _reads ??= new(LocalAccountPreferences.InboxReadsPath);
    // 仅在当前面板内复用关注和粉丝首页
    private readonly Dictionary<string, (SocialResult Result, long Until)> _firstPages = new();
    private string _tab = "inbox";
    internal static string Initial(string name) => string.IsNullOrEmpty(name) ? "" : System.Globalization.StringInfo.GetNextTextElement(name);
    internal static string L(string key) => I18nService.Instance["Social_" + key];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(InboxActive))] private bool _open;
    public bool InboxActive => Open && IsInbox;
    public event Action? Closed;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanClearInbox))] private bool _busy;
    [ObservableProperty] private string _status = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusRow))] private SocialPerson[] _people = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanMarkRead), nameof(CanClearInbox), nameof(StatusRow), nameof(EmptyInbox))] private SocialNotice[] _messages = [];
    public int StatusRow => People.Length == 0 && Messages.Length == 0 ? 2 : 3;
    public bool EmptyInbox => IsInbox && Messages.Length == 0;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasUnread), nameof(Badge), nameof(CanMarkRead), nameof(CanClearInbox))] private int _unread;
    public string Badge => Unread > 99 ? "99+" : Unread.ToString();
    public bool HasUnread => Unread > 0;
    public bool CanMarkRead => HasUnread && IsInbox && Messages.Length != 0;
    public bool CanClearInbox => IsInbox && !Busy && !HasUnread && _latest != null && Messages.Length > 0 &&
        Messages.All(m => !m.Unread);
    public bool IsInbox => _tab == "inbox";
    public bool IsFollowing => _tab == "following";
    public bool IsFans => _tab == "followers";
    public bool HasPages => _pages > 1;
    public bool HasNext => _page < _pages;
    public bool HasPrev => _page > 1;
    public int Page => _page;
    public int TotalPages => _pages;
    public event Action? ResetDetail;
    public event Action<TimingZoneChart,int>? ShowDetail;
    public event Action<string,string>? ShowProfile;

    internal void ResetAccount()
    {
        _sessionVersion = TimingUploadPage.SessionVersion;
        _reads = null;
        _badgeRevision++;
        Unread = 0;
        Close();
    }

    internal void ApplyUnread(int count)
    {
        SessionChanged();
        if (!TimingUploadPage.GameBound) { Unread = 0; return; }
        // 推送不含消息编号，存在未确认记录时先核对服务端进度
        if (Reads.Pending) _ = PollAsync(CancellationToken.None);
        else SetUnread(count);
    }

    private void SetUnread(int count)
    {
        if (Unread == count) return;
        // A notification can signal a completed review or a transfer to this account.
        if (count > Unread) ZoneListCache.Clear(ZoneList.Assets,ZoneList.Packs,ZoneList.Mods,ZoneList.Replays,ZoneList.Tracks);
        _badgeRevision++;
        Unread = count;
        if (InboxActive && !Busy) _ = ReloadAsync();
    }

    private bool SessionChanged()
    {
        var version = TimingUploadPage.SessionVersion;
        if (_sessionVersion == version) return false;
        _sessionVersion = version;
        _reads = null;
        _badgeRevision++;
        Unread = 0;
        if (Open) Close();
        return true;
    }
    internal async Task PollAsync(CancellationToken ct)
    {
        SessionChanged();
        if (!TimingUploadPage.GameBound) return;
        var revision = ++_badgeRevision;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var seen = Reads.Batch();
            var result = await TimingUploadPage.SocialAsync<SocialResult>(new { social = "badge", seen }, timeout.Token);
            if (!ct.IsCancellationRequested && !SessionChanged() && revision == _badgeRevision)
                SetUnread(Reads.Apply(result, seen));
        }
        catch (Exception) { /* Retry with the next connection attempt. */ }
    }

    public void Show(string tab, CreatorViewModel? owner)
    {
        SessionChanged();
        if (!TimingUploadPage.GameBound) return;
        Close();
        _panel = new CancellationTokenSource();
        _owner = owner;
        _tab = tab;
        Open = true;
        _ = SwitchAsync(tab);
    }

    [RelayCommand]
    public void Close()
    {
        bool wasOpen = Open;
        _panel?.Cancel();
        _panel?.Dispose();
        _panel = null;
        Open = Busy = false;
        ResetDetail?.Invoke();
        People = [];
        Messages = [];
        _owner = null;
        _latest = null;
        _firstPages.Clear();
        if (wasOpen) Closed?.Invoke();
    }

    private async Task RunAsync(Func<CancellationToken,Task> action)
    {
        if (SessionChanged() || _panel == null || Busy) return;
        var ct = _panel.Token;
        Busy = true;
        Status = "";
        try { await action(ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Status = ex is InvalidOperationException ? ex.Message : I18nService.Instance["Assets_Failed"];
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        finally { if (!ct.IsCancellationRequested) Busy = false; }
    }

    [RelayCommand]
    private Task SwitchAsync(string tab)
    {
        if (Busy) return Task.CompletedTask;
        bool switching = _tab != tab;
        _tab = tab;
        _page = _pages = 1;
        People = [];
        Messages = [];
        OnPropertyChanged(string.Empty);
        return RunAsync(ct => LoadAsync(1, null, ct, switching));
    }
    [RelayCommand] private Task FirstAsync() => FetchAsync(1);
    [RelayCommand] private Task LastAsync() => FetchAsync(_pages);
    [RelayCommand] private Task PreviousAsync() => FetchAsync(Math.Max(1,_page-1));
    [RelayCommand] private Task NextAsync() => FetchAsync(Math.Min(_pages,_page+1));
    [RelayCommand] private Task JumpPageAsync(int page) => FetchAsync(page);
    public Task ReloadAsync()
    {
        _firstPages.Clear();
        return FetchAsync(_page);
    }
    [RelayCommand] private Task MarkReadAsync() => FetchAsync(_page, _latest);
    [RelayCommand]
    private async Task ClearInboxAsync()
    {
        if (!CanClearInbox || !InboxActive || SessionChanged() || _panel == null ||
            Avalonia.Application.Current?.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime
                { MainWindow: MainWindow window }) return;
        var panel = _panel;
        var latest = _latest;
        if (!await window.ShowConfirmMessageBoxAsync(L("ConfirmClear")) || panel != _panel ||
            !CanClearInbox || SessionChanged() || !_latest!.SequenceEqual(latest!)) return;
        await RunAsync(ct => LoadAsync(1, null, ct, clear: true));
    }

    private Task FetchAsync(int page, long[]? read = null) => RunAsync(ct => LoadAsync(page, read, ct));
    private async Task LoadAsync(int page, long[]? read, CancellationToken ct, bool switching = false, bool clear = false)
    {
        var revision = IsInbox ? ++_badgeRevision : _badgeRevision;
        SocialResult result;
        if (switching && _firstPages.TryGetValue(_tab, out var saved) && saved.Until > Environment.TickCount64)
            result = saved.Result;
        else
        {
            var seen = IsInbox ? Reads.Batch() : [];
            object payload = !IsInbox ? new { social = _tab, page }
                : clear ? new { social = "clearInbox", latest = _latest, chartComments = true }
                : read != null ? new { social = _tab, page, read, chartComments = true }
                : new { social = _tab, page, seen, chartComments = true };
            result = await TimingUploadPage.SocialAsync<SocialResult>(payload, ct);
            ct.ThrowIfCancellationRequested();
            if (SessionChanged()) return;
            if (IsInbox)
                result = result with { Unread = Reads.Apply(result, seen, read != null) };
            else
            {
                if (_firstPages.Values.Any(p => p.Result.Followers != result.Followers || p.Result.Following != result.Following))
                    _firstPages.Clear();
                if (result.Page == 1) _firstPages[_tab] = (result, Environment.TickCount64 + 30_000);
            }
        }
        _page = result.Page;
        _pages = result.Pages;
        People = result.People ?? [];
        Messages = result.Messages ?? [];
        if (IsInbox)
        {
            _latest = result.Latest;
            if (revision == _badgeRevision)
            {
                _badgeRevision++;
                Unread = result.Unread;
            }
            if (Messages.Length == 0) Status = I18nService.Instance["Nav_MessagesEmpty"];
            else if (clear && !result.Cleared) Status = L("ClearChanged");
        }
        else
        {
            if (_owner != null)
            {
                _owner.Following = result.Following;
                _owner.Followers = result.Followers;
            }
            if (People.Length == 0) Status = L(IsFollowing ? "NoFollowing" : "NoFans");
        }
        OnPropertyChanged(string.Empty);
    }

    [RelayCommand]
    private Task ToggleAsync(SocialPerson person) => RunAsync(async ct =>
    {
        _firstPages.Clear();
        await TimingUploadPage.SocialAsync<Relationship>(new { social="relation", @ref=person.Ref, follow=!person.Active },ct);
        ZoneListCache.Clear(ZoneList.Assets,ZoneList.Authors);
        ExploreRanking.NotifyChanged();
        ct.ThrowIfCancellationRequested();
        if (SessionChanged()) return;
        await LoadAsync(_page,null,ct);
    });
    [RelayCommand]
    private Task OpenNoticeAsync(SocialNotice notice)
    {
        if (SessionChanged() || !InboxActive || Busy || !Messages.Any(m => ReferenceEquals(m,notice)))
            return Task.CompletedTask;
        if (notice.Unread)
        {
            Reads.Mark(notice);
            Unread = Math.Max(0, Unread - 1);
            _ = PollAsync(CancellationToken.None);
        }
        return RunAsync(ct => NavigateAsync(notice,ct));
    }

    private async Task NavigateAsync(SocialNotice notice, CancellationToken ct)
    {
        if (notice.IsFollow && notice.Profile is { Length: 32 } profile)
        {
            ShowProfile?.Invoke(profile, notice.Name);
            return;
        }
        if (notice.Chart is not { Length: 64 } id) return;
        var chart = await TimingZoneService.MessageChartAsync(id,ct);
        ct.ThrowIfCancellationRequested();
        if (SessionChanged()) return;
        ShowDetail?.Invoke(chart,notice.Slot);
    }
}
