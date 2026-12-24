using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;

namespace MdModManager.ViewModels;

internal sealed record Relationship(bool Self, bool Active, int Following, int Followers);
public sealed record SocialPerson(string Ref, string Name, bool Active, bool Fan, string? Chart, string? Profile = null, string? Portrait = null)
{
    public string Initial => SocialViewModel.Initial(Name);
    public bool CanOpen => Chart != null || Profile is { Length: 32 };
    public AvatarRef? Face => Profile is { Length: 32 } ? new AvatarRef(Profile,0,Portrait) : null;
    public string Action => SocialViewModel.L(Active ? Fan ? "Mutual" : "Followed" : Fan ? "FollowBack" : "Follow");
}

public sealed record SocialNotice(string Kind, string Name, string Title, string? Text, long Created, string? Chart, int Slot, bool Unread, string? Resource = null)
{
    public string Initial => SocialViewModel.Initial(Name);
    public string Date => DateTimeOffset.FromUnixTimeSeconds(Created).ToLocalTime().ToString("MM-dd  HH:mm");
    public string Summary => SocialViewModel.L(Kind == "transfer" ? "transfer_" + Resource : Kind) + "  " + Title;
    public bool CanOpen => Chart is { Length: 64 };
    public bool HasText => !string.IsNullOrWhiteSpace(Text);
}

internal sealed record SocialResult(int Page, int Pages, int Following, int Followers, int Unread, long[]? Latest,
    SocialPerson[]? People, SocialNotice[]? Messages);

public sealed partial class SocialViewModel : ObservableObject
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(2) };
    private CancellationTokenSource? _panel;
    private CreatorViewModel? _owner;
    private int _page, _pages, _generation;
    private int _sessionVersion;
    private bool _checking;
    private long[]? _latest;
    // 仅在当前面板内复用关注和粉丝首页
    private readonly Dictionary<string, (SocialResult Result, long Until)> _firstPages = new();
    private string _tab = "inbox";
    internal static string Initial(string name) => string.IsNullOrEmpty(name) ? "" : System.Globalization.StringInfo.GetNextTextElement(name);
    internal static string L(string key) => I18nService.Instance["Social_" + key];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(InboxActive))] private bool _open;
    public bool InboxActive => Open && IsInbox;
    public event Action? Closed;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _status = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusRow))] private SocialPerson[] _people = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanMarkRead), nameof(StatusRow), nameof(EmptyInbox))] private SocialNotice[] _messages = [];
    public int StatusRow => People.Length == 0 && Messages.Length == 0 ? 2 : 3;
    public bool EmptyInbox => IsInbox && Messages.Length == 0;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasUnread), nameof(Badge), nameof(CanMarkRead))] private int _unread;
    public string Badge => Unread > 99 ? "99+" : Unread.ToString();
    public bool HasUnread => Unread > 0;
    public bool CanMarkRead => HasUnread && IsInbox && Messages.Length != 0;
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

    public void Start()
    {
        TimingUploadPage.AccountChanged += Changed;
        _timer.Tick += Tick;
        _timer.Start();
        _ = PollAsync();
    }
    public void Stop()
    {
        TimingUploadPage.AccountChanged -= Changed;
        _timer.Stop();
        _timer.Tick -= Tick;
        Close();
    }
    private void Changed() => Dispatcher.UIThread.Post(() =>
    {
        if (!_timer.IsEnabled) return;
        Unread = 0;
        Close();
        _ = PollAsync();
    });
    private void Tick(object? sender, EventArgs e) => _ = PollAsync();
    private bool SessionChanged()
    {
        var version = TimingUploadPage.SessionVersion;
        if (_sessionVersion == version) return false;
        _sessionVersion = version;
        Unread = 0;
        if (Open) Close();
        return true;
    }
    private async Task PollAsync()
    {
        SessionChanged();
        if (_checking || Busy) return;
        if (!TimingUploadPage.GameBound) { Unread = 0; if (Open) Close(); return; }
        _checking = true;
        var generation = _generation;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var result = await TimingUploadPage.SocialAsync<SocialResult>(new { social = "badge" }, timeout.Token);
            if (generation != _generation || SessionChanged() || Busy || result.Unread == Unread) return;
            if (InboxActive) await ReloadAsync();
            else Unread = result.Unread;
        }
        catch (Exception) { /* A missed poll should never interrupt a foreground task. */ }
        finally { _checking = false; }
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
        _generation++;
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
    public Task ReloadAsync()
    {
        _firstPages.Clear();
        return FetchAsync(_page);
    }
    [RelayCommand] private Task MarkReadAsync() => FetchAsync(_page, _latest);
    private Task FetchAsync(int page, long[]? read = null) => RunAsync(ct => LoadAsync(page, read, ct));
    private async Task LoadAsync(int page, long[]? read, CancellationToken ct, bool switching = false)
    {
        SocialResult result;
        if (switching && _firstPages.TryGetValue(_tab, out var saved) && saved.Until > Environment.TickCount64)
            result = saved.Result;
        else
        {
            object payload = read == null ? new { social = _tab, page } : new { social = _tab, page, read };
            result = await TimingUploadPage.SocialAsync<SocialResult>(payload, ct);
            ct.ThrowIfCancellationRequested();
            if (SessionChanged()) return;
            if (!IsInbox)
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
            Unread = result.Unread;
            if (Messages.Length == 0) Status = I18nService.Instance["Nav_MessagesEmpty"];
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
        ct.ThrowIfCancellationRequested();
        if (SessionChanged()) return;
        await LoadAsync(_page,null,ct);
    });
    [RelayCommand]
    private Task OpenNoticeAsync(SocialNotice notice) => RunAsync(async ct =>
    {
        if (notice.Chart is not { Length: 64 } id) return;
        var chart = await TimingZoneService.MessageChartAsync(id,ct);
        ct.ThrowIfCancellationRequested();
        if (SessionChanged()) return;
        ShowDetail?.Invoke(chart,notice.Slot);
    });
}
