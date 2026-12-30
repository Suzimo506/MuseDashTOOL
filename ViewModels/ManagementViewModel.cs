using System.IO;
using System.Text.Json;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Services;
using MdModManager.Views;

namespace MdModManager.ViewModels;

public sealed record ManagementBadges(bool Reports = false, bool Reviews = false, bool Users = false, bool Packs = false)
{
    public bool Any => Reports || Reviews || Users || Packs;

    internal static ManagementBadges From(string[] roles, string[] pending)
    {
        var super = roles.Contains("super");
        var moderate = super || roles.Contains("admin");
        return new(moderate && pending.Contains("reports"), super && pending.Contains("reviews"),
            moderate && pending.Contains("users"), (super || roles.Contains("reviewer")) && pending.Contains("packReviews"));
    }
}

public partial class MainWindowViewModel
{
    [ObservableProperty] private bool _canManage;
    [ObservableProperty] private ManagementBadges _managementDots = new();
    public bool IsManagement => CurrentPage is ManagementViewModel;
    public ManagementViewModel? ManagementPage => CurrentPage as ManagementViewModel;
    private CancellationTokenSource? _roleCheck;
    private string[] _staffRoles = [];

    private async Task RefreshManagementAsync(CancellationToken ct)
    {
        if (TimingUploadPage.Username == null) return;
        var session = TimingUploadPage.SessionVersion;
        using var check = CancellationTokenSource.CreateLinkedTokenSource(ct);
        check.CancelAfter(TimeSpan.FromSeconds(15));
        _roleCheck = check;
        string[] roles;
        string[]? pending;
        try
        {
            var result = await TimingZoneService.CommunityAsync(new { manage = "role", launch = TimingDevice.LaunchId }, check.Token);
            if (check.IsCancellationRequested || session != TimingUploadPage.SessionVersion) return;
            roles = result.GetProperty("roles").Deserialize<string[]>() ?? [];
            pending = result.TryGetProperty("pending", out var groups) ? groups.Deserialize<string[]>() : null;
        }
        catch (Exception) { return; }
        finally { if (_roleCheck == check) _roleCheck = null; }
        ApplyManagementState(roles, pending ?? []);
    }

    private void ApplyManagementState(string[] roles, string[] pending)
    {
        var changed = !_staffRoles.SequenceEqual(roles);
        _staffRoles = roles;
        CanManage = roles.Any(role => role is "super" or "admin" or "reviewer");
        ManagementDots = ManagementBadges.From(roles, pending);
        if (!changed || !IsManagement) return;
        if (CanManage) NavigateToManagement();
        else
        {
            CleanupCurrentPage();
            CurrentPage = CommunityToolkit.Mvvm.DependencyInjection.Ioc.Default.GetRequiredService<WelcomeViewModel>();
        }
    }

    [RelayCommand]
    private void NavigateToManagement()
    {
        if (!CanManage) return;
        CleanupCurrentPage();
        var vm = new ManagementViewModel(_staffRoles);
        vm.PendingChanged += pending =>
        {
            _roleCheck?.Cancel();
            ManagementDots = ManagementBadges.From(_staffRoles, pending);
        };
        CurrentPage = vm;
        _ = vm.SearchCommand.ExecuteAsync(null);
    }
}

public sealed partial record ManagementRow(string Id, string Title, string Detail, string State, string Owner, int Ref,
    byte[]? PackCover = null, string? PackSubmitter = null, string? PackDescription = null,
    long PackId = 0, bool SeriesCover = false, LoginStatus? Login = null, string[]? Roles = null,
    string? Source = null, uint CommentId = 0, int Slot = 0, string? Body = null,
    string? BanVersion = null, long BanUntil = 0, long BanNow = 0, string[]? BanKinds = null, uint? ParentId = null,
    ReviewTrack[]? ReviewTracks = null, string? ModSummary = null, string? ModIntro = null, string? ModChanges = null, string? ModOriginal = null, bool ModRename = false)
{
    public string[]? Exemptions { get; init; }
    public bool IntroOnly => ModOriginal != null;
    public string OriginalLabel => I18nService.Instance[ModRename ? "Mod_OldName" : "Mod_OldIntro"];
    public string ProposedLabel => I18nService.Instance[ModRename ? "Mod_NewName" : "Mod_NewIntro"];
    public bool HasModReview => ModSummary != null;
    public bool ShowDetail => !HasReviewFiles && !HasModReview;
    public bool HasReviewFiles => ReviewTracks is { Length: > 0 };
    public string ReviewSummary => !HasReviewFiles ? "" :
        string.Format(I18nService.Instance["Zone_TrackCount"], ReviewTracks!.Length) +
        $"  ·  {ReviewTracks.Sum(t => t.Size) / 1048576d:0.##} MiB";
    public bool IsComment => Source == "comment" && CommentId > 0;
    public bool IsReplayReport => Source == "replay";
    public bool ShowReportedText => IsComment || IsReplayReport && !string.IsNullOrEmpty(Body);
    public bool HasReportChart => !IsComment || Id.Length == 64;
    public string ReportSource => ManagementViewModel.L(IsReplayReport ? "reportReplay" : !IsComment ? "reportChart" : ParentId switch
    {
        0 => "reportRoot", > 0 => "reportReply", _ => "reportComment"
    });
    public Avalonia.Media.Imaging.Bitmap? Cover { get; } = PackCover is { Length: > 0 and <= 300000 }
        ? new Avalonia.Media.Imaging.Bitmap(new MemoryStream(PackCover)) : null;
    public string Submission => PackSubmitter == null ? "" : string.Join("  ·  ",
        PackId == 0 ? ManagementViewModel.L("packNew") : $"{ManagementViewModel.L("packEdit")} #{PackId}",
        PackSubmitter, ManagementViewModel.L(SeriesCover ? "packSeries" : Cover == null ? "packKept" : "packArt"));
    public bool HasLogin => Login != null;
    public bool ToolRegistration { get; init; }
    public bool Flagged => Login?.Flagged == true;
    public bool HasRole => Roles is { Length: > 0 } || State == "admin";
    public string[] RoleNames => (Roles is { Length: > 0 } ? Roles : State == "admin" ? ["admin"] : Array.Empty<string>())
        .Select(ManagementViewModel.L).ToArray();
    public string Label => Roles is { Length: > 0 } ? string.Join(" · ", RoleNames) :
        State.Length == 0 ? "" : ManagementViewModel.L(State);
    public string Choice => $"{Title}  ·  {Id}";
}
public sealed record ManagementAction(string Key, ManagementRow Row)
{
    public string Label => ManagementViewModel.L(Key);
    public bool Danger => Key is "hideReplay" or "hideComment" or "packHide" or "packDelete" or "replayDelete" or "delete" or "ban" or "reject" or "packReject" or "deprecate" or "grantSuper" or "revokeAdmin" or "revokeReviewer"
        or "revokeModExempt" or "revokePackExempt";
    public bool Primary => Key is "review" or "approve" or "restore" or "packRestore" or "packApprove";
}
public sealed partial class ManagementEntry(ManagementRow row, ManagementAction[] actions) : ObservableObject
{
    [ObservableProperty] private ManagementRow _row = row;
    [ObservableProperty] private ManagementAction[] _actions = actions;
    [ObservableProperty] private bool _rolesOpen;
    [ObservableProperty] private bool _selected;
}
internal sealed record ManagementPageData(ManagementRow[] Items, bool More, string[]? Pending, int TotalPages = 0,
    int TransferBatchSize = 1, string? Category = null);

public sealed partial class ManagementViewModel : ViewModelBase, IDisposable
{
    internal event Action<string[]>? PendingChanged;
    private readonly CancellationTokenSource _life = new();
    private readonly int _session = TimingUploadPage.SessionVersion;
    private bool _disposed;
    public bool Super { get; }
    public bool CanAudit { get; }
    public bool CanModerate { get; }
    public string PackGroup => Super ? "packs" : "packReviews";
    public ManagementViewModel(string[] roles)
    {
        Super = roles.Contains("super");
        CanAudit = Super || roles.Contains("reviewer");
        CanModerate = Super || roles.Contains("admin");
        _group = CanModerate ? "reports" : "packReviews";
    }
    private bool Allowed(string group) => group switch
    {
        "users" or "reports" or "gameBans" => CanModerate,
        "charts" or "packReviews" or "packs" or "hiddenPacks" => CanAudit,
        "reviews" or "mods" or "replays" or "history" or "news" or "monitor" => Super,
        _ => false
    };
    internal static string L(string key) => I18nService.Instance["Manage_" + key];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Prompt), nameof(Placeholder), nameof(Reports),
        nameof(Reviews), nameof(Users), nameof(GameBans), nameof(Charts), nameof(Packs), nameof(PackReviews), nameof(LivePacks), nameof(HiddenPacks), nameof(CanShowDetails),
        nameof(Mods), nameof(Replays), nameof(History), nameof(News), nameof(CanTransfer), nameof(Monitoring), nameof(RegularList))]
    private string _group = "reports";
    [ObservableProperty] private string _query = "";
    private string _appliedQuery = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private int _page = 1;
    [ObservableProperty] private int _totalPages;
    [ObservableProperty] private bool _next;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Empty), nameof(ReviewPack))] private ManagementEntry[] _items = [];
    public ManagementRow? ReviewPack => PackReviews && Items.Length == 1 && Items[0].Row.HasReviewFiles ? Items[0].Row : null;
    [ObservableProperty] private ManagementRow? _roleTarget;
    [ObservableProperty] private ManagementAction[] _roleActions = [];
    [ObservableProperty] private string _recipientQuery = "";
    [ObservableProperty] private ManagementRow[] _recipients = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAssign), nameof(SelectionLabel))] private ManagementRow? _recipient;
    public bool Previous => Page > 1;
    public bool HasPages => Previous || Next;
    public bool Empty => Items.Length == 0 && !Busy && Status.Length == 0;
    public string Title => L(HiddenPacks ? "packs" : Group);
    public string Prompt => L(Charts && !Super ? "chartReview_hint" : Group + "_hint");
    public string Placeholder => L(GameBans ? "gameSearch" : Users ? "userSearch" : "search");
    public bool Reports => Group == "reports";
    public bool Reviews => Group == "reviews";
    public bool Users => Group == "users";
    [ObservableProperty] private bool _alertsOnly;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AllSelected), nameof(MembersSelected), nameof(ReviewersSelected),
        nameof(AdminsSelected), nameof(SuperSelected), nameof(BannedSelected), nameof(VisibleSelected), nameof(HiddenSelected), nameof(DeprecatedSelected))]
    private string _category = "all";
    public bool AllSelected => Category == "all";
    public bool MembersSelected => Category == "member";
    public bool ReviewersSelected => Category == "reviewer";
    public bool AdminsSelected => Category == "admin";
    public bool SuperSelected => Category == "super";
    public bool BannedSelected => Category == "banned";
    public bool VisibleSelected => Category == "visible";
    public bool HiddenSelected => Category == "hidden";
    public bool DeprecatedSelected => Category == "deprecated";
    public object ListPositionKey => (Group, _appliedQuery, Category, AlertsOnly, Page);

    [RelayCommand] private Task FilterAsync(string category) => RunAsync(async ct =>
    {
        if ((!Users && !Charts && !Mods) || category == Category) return;
        await LoadAsync(1, ct, search: Query.Trim(), category: category);
    });
    [RelayCommand] private Task ToggleAlertsAsync() => RunAsync(async ct =>
    {
        if (Users) await LoadAsync(1, ct, search: Query.Trim(), alertsOnly: !AlertsOnly);
    });
    public bool Charts => Group == "charts";
    public bool LivePacks => Group == "packs";
    public bool HiddenPacks => Group == "hiddenPacks";
    public bool Packs => LivePacks || HiddenPacks || PackReviews;
    public bool CanShowDetails => (Charts || Packs || Replays) && Allowed(Group);
    public bool PackReviews => Group == "packReviews";
    public bool Mods => Group == "mods";
    public bool Replays => Group == "replays";
    public bool History => Group == "history";
    private static MainWindow? Window => (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as MainWindow;

    private string[] Actions(ManagementRow row) => Group switch
    {
        "reports" when row.IsReplayReport => ["dismissReplay","hideReplay"],
        "reports" when row.IsComment => ["dismissComment","hideComment"],
        "reports" => row.State == "open" ? ["dismiss","hide","delete"] : ["dismiss","delete"],
        "packReviews" => ["packReject","packApprove"],
        "reviews" when row.IntroOnly => ["reject","approve"],
        "reviews" => ["review","reject","approve"],
        "gameBans" when CanModerate && row.IsGameBan => ["gameUnban"],
        "users" when row.Id == "0" => [],
        "users" when row.Roles?.Contains("super") == true => Super && row.Exemptions != null ? ["permissions"] : [],
        "users" when row.State == "banned" => ["unban"],
        "users" when row.State == "admin" => Super ? ["permissions"] : [],
        "users" => Super ? ["permissions","ban"] : ["ban"],
        "charts" => Super ? [row.State == "visible" ? "hide" : "restore","transfer","delete"] :
            [row.State == "visible" ? "hide" : "restore","delete"],
        "mods" when row.State == "hidden" => ["transfer"],
        "mods" => [row.State == "deprecated" ? "unDeprecate" : "deprecate", "transfer"],
        "packs" when CanAudit => Super ? ["packHide","transfer","packDelete"] : ["packHide","transfer"],
        "hiddenPacks" when CanAudit => Super ? ["packRestore","packDelete"] : ["packRestore"],
        "replays" when Super => ["transfer","replayDelete"],
        _ => []
    };

    private async Task RunAsync(Func<CancellationToken,Task> action)
    {
        if (_disposed || Busy) return;
        Busy = true;
        Status = "";
        OnPropertyChanged(nameof(Empty));
        try
        {
            CheckSession();
            await action(_life.Token);
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception ex) { Status = ex is InvalidOperationException ? ex.Message : L("failed"); }
        finally { Busy = false; OnPropertyChanged(nameof(Empty)); }
    }

    private void CheckSession()
    {
        if (_disposed || _session != TimingUploadPage.SessionVersion) throw new InvalidOperationException(L("failed"));
    }

    private async Task<ManagementPageData> FetchAsync(string group, string q, int page, CancellationToken ct,
        bool alertsOnly = false, string category = "all")
    {
        var result = await TimingZoneService.CommunityAsync(new { manage = "list", group, q = q.Trim(), page, alertsOnly, category }, ct);
        CheckSession();
        var data = result.Deserialize<ManagementPageData>(JsonSerializerOptions.Web) ?? throw new InvalidDataException();
        if (category != "all" && data.Category != category) throw new InvalidOperationException(L("failed"));
        return data;
    }

    private async Task LoadAsync(int page, CancellationToken ct, string? keepRoleId = null, string? search = null,
        string? category = null, bool? alertsOnly = null)
    {
        if (!Allowed(Group)) return;
        if (Monitoring) { await LoadMonitorAsync(ct); return; }
        if (News) { await LoadNewsAsync(ct); return; }
        var query = search ?? _appliedQuery;
        var filter = category ?? Category;
        var alerts = Users && (alertsOnly ?? AlertsOnly);
        var data = await FetchAsync(Group, query, page, ct, alerts, filter);
        if (data.Items.Length == 0 && page > 1)
        {
            page = data.TotalPages > 0 ? data.TotalPages : page - 1;
            data = await FetchAsync(Group, query, page, ct, alerts, filter);
        }
        Category = filter;
        AlertsOnly = alerts;
        if (keepRoleId == null) ClearRows();
        ApplyPage(data, page, query, keepRoleId);
    }

    private void ApplyPage(ManagementPageData data, int page, string query, string? keepRoleId = null)
    {
        _appliedQuery = query;
        if (data.Pending != null) PendingChanged?.Invoke(data.Pending);
        UpdateRows(data.Items, keepRoleId);
        UpdateBanTimer();
        UpdateSelection();
        Next = data.More;
        Page = page;
        UpdatePageCount(data, page, query.Trim());
        OnPropertyChanged(nameof(ListPositionKey));
        OnPropertyChanged(nameof(Previous));
        OnPropertyChanged(nameof(HasPages));
    }

    private readonly Dictionary<(string Group, string Query, bool Alerts, string Category), (int Pages, long Until)> _pageCounts = [];
    private CancellationTokenSource? _countRequest;
    private (string Group, string Query, bool Alerts, string Category) _countKey;
    private Task? _countTask;

    private void UpdatePageCount(ManagementPageData data, int page, string query)
    {
        var key = (Group, query, Users && AlertsOnly, Category);
        int total = data.TotalPages > 0 ? data.TotalPages : data.More ? 0 : page;
        if (total == 0 && _pageCounts.TryGetValue(key, out var cached) &&
            cached.Until > Environment.TickCount64 && cached.Pages > page)
            total = cached.Pages;
        TotalPages = total;
        if (_countKey == key && total == 0 && _countRequest != null) return;
        _countRequest?.Cancel();
        _countRequest = null;
        _countTask = null;
        _countKey = key;
        if (total == 0)
        {
            _countRequest = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
            _countTask = CountLegacyPagesAsync(key, page, _countRequest);
        }
        else if (data.TotalPages > 0 || !data.More) RememberCount(key, total);
    }

    private void RememberCount((string Group, string Query, bool Alerts, string Category) key, int pages)
    {
        if (_pageCounts.Count >= 32) _pageCounts.Clear();
        _pageCounts[key] = (pages, Environment.TickCount64 + 60_000);
    }

    // Older servers only send "more". Keep page one interactive while locating
    // the end; a quick tab switch cancels the probe before any extra requests.
    private async Task CountLegacyPagesAsync((string Group, string Query, bool Alerts, string Category) key,
        int start, CancellationTokenSource request)
    {
        using (request)
        try
        {
            var ct = request.Token;
            await Task.Delay(300, ct);
            var (last, result) = await FindLastPageAsync(start, 0, p =>
                FetchAsync(key.Group, key.Query, p, ct, key.Alerts, key.Category));
            foreach (var row in result.Items) row.Cover?.Dispose();
            if (request == _countRequest && !ct.IsCancellationRequested && last > Page)
            {
                RememberCount(key, last);
                TotalPages = last;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { RuntimeLog.Write("ManagementPages", ex.GetType().Name); }
        finally { if (_countRequest == request) _countRequest = null; }
    }

    private void UpdateRows(ManagementRow[] rows, string? keepRoleId)
    {
        ManagementAction[] Buttons(ManagementRow row) =>
            Actions(row).Select(key => new ManagementAction(key, row)).ToArray();

        // Keep the existing controls (and scroll position) when only permissions changed.
        if (keepRoleId != null && Items.Select(x => x.Row.Id).SequenceEqual(rows.Select(x => x.Id)))
        {
            for (int i = 0; i < rows.Length; i++)
            {
                Items[i].Row = rows[i];
                Items[i].Actions = Buttons(rows[i]);
            }
        }
        else Items = rows.Select(row => new ManagementEntry(row, Buttons(row))).ToArray();

        if (keepRoleId == null) return;
        var target = Items.FirstOrDefault(x => x.Row.Id == keepRoleId);
        if (target != null && target.Actions.Any(a => a.Key == "permissions")) OpenRoles(target);
        else CloseRoles();
    }

    [RelayCommand] private Task SearchAsync() => RunAsync(ct => LoadAsync(1, ct, search: Query.Trim()));
    [RelayCommand] private Task JumpPageAsync(int page) => RunAsync(ct => LoadAsync(page, ct));
    [RelayCommand] private Task FirstAsync() => RunAsync(ct => LoadAsync(1,ct));
    [RelayCommand] private Task LastAsync() => RunAsync(async ct =>
    {
        if (!Next || !Allowed(Group) || News) return;
        var query = _appliedQuery;
        if (_countTask != null) await _countTask;
        ct.ThrowIfCancellationRequested();
        var (page, data) = await FindLastPageAsync(Page, _countKey.Query == query.Trim() ? TotalPages : 0,
            p => FetchAsync(Group, query, p, ct, Users && AlertsOnly, Category));
        ClearRows();
        ApplyPage(data, page, query);
    });

    // New servers return the filtered count. Older ones only expose "more":
    // bound the end exponentially, then bisect without downloading every page.
    internal static async Task<(int, ManagementPageData)> FindLastPageAsync(
        int current, int total, Func<int, Task<ManagementPageData>> fetch)
    {
        const int limit = 99999;
        int low = 1, high = limit, page = Math.Min(limit, total > 0 ? total : current + 1);
        while (true)
        {
            var data = await fetch(page);
            if ((!data.More && (page == 1 || data.Items.Length != 0)) || low == high)
                return (page, data);
            foreach (var row in data.Items) row.Cover?.Dispose();
            if (data.TotalPages > 0)
            {
                // The number of matches can change between requests.
                page = Math.Clamp(data.TotalPages, 1, limit);
                return (page, await fetch(page));
            }
            if (data.More) low = Math.Min(limit, page + 1);
            else high = page - 1;
            page = high == limit ? Math.Min(limit, page * 2) : low + (high - low) / 2;
        }
    }
    [RelayCommand] private Task BackAsync() => RunAsync(ct => LoadAsync(Math.Max(1,Page-1),ct));
    [RelayCommand] private Task ForwardAsync() => RunAsync(ct => LoadAsync(Page+1,ct));
    [RelayCommand] private Task SelectAsync(string group) => RunAsync(async ct =>
    {
        if (!Allowed(group)) return;
        // Keep the current page intact until its replacement is ready, including on a failed request.
        ManagementPageData data;
        if (group == "monitor")
        {
            await LoadMonitorAsync(ct);
            data = new([], false, null);
        }
        else if (group == "news")
        {
            if (News) return;
            await LoadNewsAsync(ct);
            data = new([], false, null);
        }
        else data = await FetchAsync(group, "", 1, ct);
        var previous = Items;
        CancelTransfer();
        CloseChart();
        CloseRoles();
        AlertsOnly = false;
        Category = "all";
        ClearBanForm();
        Group = group;
        if (!Monitoring) { Dashboard = null; ShowRanking = false; MonitorQuery = null; }
        Query = "";
        ApplyPage(data, 1, "");
        foreach (var entry in previous) entry.Row.Cover?.Dispose();
    });

    [RelayCommand]
    private Task ActAsync(ManagementAction action) => RunAsync(async ct =>
    {
        var row = action.Row;
        var entry = Items.FirstOrDefault(x => x.Row == row);
        var changingRole = Super && Users && RoleTarget == row && RoleActions.Contains(action);
        if (entry == null || (!entry.Actions.Contains(action) && !changingRole)) return;
        if (action.Key == "gameUnban")
        {
            await ReleaseGameBanAsync(row, ct);
            return;
        }
        if (action.Key == "permissions")
        {
            if (RoleTarget == row) { CloseRoles(); return; }
            CloseRoles();
            OpenRoles(entry);
            return;
        }
        if (action.Key == "transfer")
        {
            if (!CanTransfer) return;
            Selecting = true;
            ToggleSelection(entry);
            return;
        }
        if (Window is not { } window) return;
        if (action.Key == "review")
        {
            var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = L("review"), SuggestedFileName = $"review-{row.Id[..12]}.dll.pending",
                DefaultExtension = "pending", ShowOverwritePrompt = true
            });
            if (file == null) return;
            CheckSession();
            var bytes = await CommunityFiles.DownloadAsync(row.Id,true,ct);
            CheckSession();
            await using (var stream = await file.OpenWriteAsync())
            {
                stream.SetLength(0);
                await stream.WriteAsync(bytes,ct);
            }
            CheckSession();
            var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA512.HashData(bytes));
            await TimingZoneService.CommunityAsync(new { manage = "received", id = row.Id, digest }, ct);
            Status = L("downloaded");
            return;
        }
        if (action.Key is "reject" or "packReject")
        {
            var returned = await ReviewReturnDialog.ShowAsync(window, action.Key == "packReject", row.Title, async reason =>
            {
                CheckSession();
                await TimingZoneService.CommunityAsync(new { manage = action.Key, id = row.Id, reason }, ct);
                ZoneListCache.Clear(action.Key == "reject" ? ZoneList.Mods : ZoneList.Packs);
            });
            if (!returned) return;
            CheckSession();
            Status = L("returned");
            await LoadAsync(Page,ct);
            return;
        }
        var warn = action.Key switch { "approve" => L(row.ModRename ? "verifyRename" : row.IntroOnly ? "verifyIntro" : "verify"), "delete" => L("permanent"),
            "replayDelete" => L("replayDeleteWarning"),
            "packHide" => L("packHideWarning"), "packDelete" => L("packDeleteWarning"),
            "grantModExempt" => L("modExemptWarning"),
            "grantPackExempt" => L("packExemptWarning"),
            "revokeModExempt" or "revokePackExempt" => L("revokeExemptWarning"),
            "grantSuper" => L("superWarning"), _ => "" };
        if (action.Key == "hideComment")
            warn = L(row.ParentId > 0 ? "removeReplyWarning" : "removeCommentWarning");
        var target = row.IsComment ? $"{row.Title} · {row.ReportSource} #{row.CommentId}\n{row.Body}" :
            Replays || row.IsReplayReport ? $"{row.Title}\n{row.Detail}" : Users ? $"{row.Title} · UID {row.Id}" : row.Title;
        if (action.Key is not ("deprecate" or "unDeprecate") &&
            !await window.ShowConfirmMessageBoxAsync($"{action.Label} · {target}？\n{warn}")) return;
        CheckSession();
        bool packAction = action.Key is "packHide" or "packRestore" or "packDelete";
        if (action.Key == "packDelete" && !Super) return;
        if (packAction && (!CanAudit || !(LivePacks || HiddenPacks))) return;
        object payload = packAction || action.Key == "replayDelete"
            ? new { manage = action.Key, id = row.Id, state = row.State, owner = row.Owner }
            : new { manage = action.Key, id = row.Id, @ref = row.Ref };
        var result = await TimingZoneService.CommunityAsync(payload, ct);
        if (changingRole) TimingZoneService.InvalidateTeam();
        if (action.Key is "approve" or "deprecate" or "unDeprecate")
        {
            ZoneListCache.Clear(ZoneList.Mods);
            CommunityToolkit.Mvvm.DependencyInjection.Ioc.Default.GetService<IModCatalogService>()?.Invalidate();
        }
        if (action.Key is "replayDelete" or "hideReplay") ZoneListCache.Clear(ZoneList.Replays);
        if (action.Key == "hideComment") ZoneListCache.Clear(ZoneList.Community);
        CheckSession();
        while (action.Key == "packApprove" && result.TryGetProperty("remaining",out var remaining)
               && remaining.GetInt32() is > 0 and <= 200)
        {
            Status = string.Format(I18nService.Instance["Pack_Sync"],remaining.GetInt32());
            CheckSession();
            result = await TimingZoneService.CommunityAsync(payload,ct);
            CheckSession();
        }
        if (packAction || action.Key is "packApprove" or "hide" or "restore" or "delete")
            TimingZoneService.InvalidatePackCatalog();
        if (!changingRole) Status = result.GetProperty("result").GetString() ?? "";
        if (action.Key is "deprecate" or "unDeprecate")
        {
            Status = $"{row.Title} · {L(action.Key == "deprecate" ? "deprecated" : "visible")}";
        }
        await LoadAsync(Page,ct, changingRole ? row.Id : null);
    });

    private void OpenRoles(ManagementEntry entry)
    {
        var row = entry.Row;
        RoleTarget = row;
        var actions = new List<ManagementAction>();
        if (Super && row.Roles?.Contains("super") != true)
        {
            actions.Add(new(row.Roles?.Contains("reviewer") == true ? "revokeReviewer" : "grantReviewer", row));
            actions.Add(new(row.Roles?.Contains("admin") == true ? "revokeAdmin" : "grantAdmin", row));
            actions.Add(new("grantSuper", row));
        }
        if (Super && row.Exemptions is { } grants)
        {
            actions.Add(new(grants.Contains("mod") ? "revokeModExempt" : "grantModExempt", row));
            actions.Add(new(grants.Contains("pack") ? "revokePackExempt" : "grantPackExempt", row));
        }
        RoleActions = actions.ToArray();
        entry.RolesOpen = true;
    }

    [RelayCommand] private void CloseRoles()
    {
        foreach (var entry in Items) entry.RolesOpen = false;
        RoleTarget = null;
        RoleActions = [];
    }

    private void ClearRows()
    {
        CloseChart();
        CloseRoles();
        var old = Items;
        Items = [];
        foreach (var entry in old) entry.Row.Cover?.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _banTimer?.Stop();
        _life.Cancel();
        _life.Dispose();
        DraftImage?.Dispose();
        ClearRows();
        CancelTransfer();
        Status = "";
    }
}
