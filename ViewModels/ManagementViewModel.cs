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
    private readonly DispatcherTimer _managementTimer = new() { Interval = TimeSpan.FromMinutes(2) };
    private CancellationTokenSource? _roleCheck;
    private string[] _staffRoles = [];

    internal void StartManagementChecks()
    {
        TimingUploadPage.AccountChanged += AccountRoleChanged;
        _managementTimer.Tick += CheckManagement;
        _managementTimer.Start();
        AccountRoleChanged();
    }

    internal void StopManagementChecks()
    {
        TimingUploadPage.AccountChanged -= AccountRoleChanged;
        _managementTimer.Stop();
        _managementTimer.Tick -= CheckManagement;
        _roleCheck?.Cancel();
        ManagementPage?.Dispose();
    }

    private void AccountRoleChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!_managementTimer.IsEnabled) return;
        _roleCheck?.Cancel();
        ApplyManagementState([], []);
        _ = RefreshManagementAsync();
    });

    private void CheckManagement(object? sender, EventArgs e)
    {
        if (_roleCheck == null) _ = RefreshManagementAsync();
    }

    private async Task RefreshManagementAsync()
    {
        if (TimingUploadPage.Username == null) return;
        var session = TimingUploadPage.SessionVersion;
        using var check = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        _roleCheck = check;
        string[] roles;
        string[]? pending;
        try
        {
            var result = await TimingZoneService.CommunityAsync(new { manage = "role" }, check.Token);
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

public sealed record ManagementRow(string Id, string Title, string Detail, string State, string Owner, int Ref,
    byte[]? PackCover = null, string? PackSubmitter = null, string? PackDescription = null,
    long PackId = 0, bool SeriesCover = false, LoginStatus? Login = null, string[]? Roles = null)
{
    public Avalonia.Media.Imaging.Bitmap? Cover { get; } = PackCover is { Length: > 0 and <= 300000 }
        ? new Avalonia.Media.Imaging.Bitmap(new MemoryStream(PackCover)) : null;
    public string Submission => PackSubmitter == null ? "" : string.Join("  ·  ",
        PackId == 0 ? ManagementViewModel.L("packNew") : $"{ManagementViewModel.L("packEdit")} #{PackId}",
        PackSubmitter, ManagementViewModel.L(SeriesCover ? "packSeries" : Cover == null ? "packKept" : "packArt"));
    public bool HasLogin => Login != null;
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
    public bool Danger => Key is "delete" or "ban" or "reject" or "packReject" or "deprecate" or "grantSuper" or "revokeAdmin" or "revokeReviewer";
    public bool Primary => Key is "review" or "approve" or "restore" or "packApprove";
}
public sealed partial class ManagementEntry(ManagementRow row, ManagementAction[] actions) : ObservableObject
{
    [ObservableProperty] private ManagementRow _row = row;
    [ObservableProperty] private ManagementAction[] _actions = actions;
    [ObservableProperty] private bool _rolesOpen;
    [ObservableProperty] private bool _selected;
}
internal sealed record ManagementPageData(ManagementRow[] Items, bool More, string[]? Pending);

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
        "users" or "reports" => CanModerate,
        "charts" or "packReviews" => CanAudit,
        "reviews" or "packs" or "mods" or "replays" or "history" or "news" => Super,
        _ => false
    };
    internal static string L(string key) => I18nService.Instance["Manage_" + key];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Prompt), nameof(Placeholder), nameof(Reports),
        nameof(Reviews), nameof(Users), nameof(Charts), nameof(Packs), nameof(PackReviews),
        nameof(Mods), nameof(Replays), nameof(History), nameof(News), nameof(CanTransfer))]
    private string _group = "reports";
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private int _page = 1;
    [ObservableProperty] private bool _next;
    [ObservableProperty] private ManagementEntry[] _items = [];
    [ObservableProperty] private ManagementRow? _roleTarget;
    [ObservableProperty] private ManagementAction[] _roleActions = [];
    [ObservableProperty] private string _recipientQuery = "";
    [ObservableProperty] private ManagementRow[] _recipients = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAssign))] private ManagementRow? _recipient;
    public bool Previous => Page > 1;
    public bool HasPages => Previous || Next;
    public bool Empty => Items.Length == 0 && !Busy && Status.Length == 0;
    public string Title => L(Group);
    public string Prompt => L(Charts && !Super ? "chartReview_hint" : Group + "_hint");
    public string Placeholder => L(Group == "users" ? "userSearch" : "search");
    public bool Reports => Group == "reports";
    public bool Reviews => Group == "reviews";
    public bool Users => Group == "users";
    [ObservableProperty] private bool _alertsOnly;
    [RelayCommand] private Task ToggleAlertsAsync() => RunAsync(async ct =>
    {
        if (!Users) return;
        AlertsOnly = !AlertsOnly;
        await LoadAsync(1,ct);
    });
    public bool Charts => Group == "charts";
    public bool Packs => Group is "packs" or "packReviews";
    public bool PackReviews => Group == "packReviews";
    public bool Mods => Group == "mods";
    public bool Replays => Group == "replays";
    public bool History => Group == "history";
    private static MainWindow? Window => (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as MainWindow;

    private string[] Actions(ManagementRow row) => Group switch
    {
        "reports" => row.State == "open" ? ["dismiss","hide","delete"] : ["dismiss","delete"],
        "packReviews" => ["packReject","packApprove"],
        "reviews" => ["review","reject","approve"],
        "users" when row.Roles?.Contains("super") == true => [],
        "users" when row.State == "banned" => ["unban"],
        "users" when row.State == "admin" => Super ? ["permissions"] : [],
        "users" => Super ? ["permissions","ban"] : ["ban"],
        "charts" => Super ? [row.State == "visible" ? "hide" : "restore","transfer","delete"] :
            [row.State == "visible" ? "hide" : "restore","delete"],
        "mods" => [row.State == "deprecated" ? "unDeprecate" : "deprecate", "transfer"],
        "replays" or "packs" => ["transfer"],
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

    private async Task<ManagementPageData> FetchAsync(string group, string q, int page, CancellationToken ct, bool alertsOnly = false)
    {
        var result = await TimingZoneService.CommunityAsync(new { manage = "list", group, q = q.Trim(), page, alertsOnly }, ct);
        CheckSession();
        return result.Deserialize<ManagementPageData>(JsonSerializerOptions.Web) ?? throw new InvalidDataException();
    }

    private async Task LoadAsync(int page, CancellationToken ct, string? keepRoleId = null)
    {
        if (!Allowed(Group)) return;
        if (News) { await LoadNewsAsync(ct); return; }
        if (keepRoleId == null) ClearRows();
        var data = await FetchAsync(Group, Query, page, ct, Users && AlertsOnly);
        if (data.Items.Length == 0 && page > 1)
            data = await FetchAsync(Group, Query, --page, ct, Users && AlertsOnly);
        ApplyPage(data, page, keepRoleId);
    }

    private void ApplyPage(ManagementPageData data, int page, string? keepRoleId = null)
    {
        if (data.Pending != null) PendingChanged?.Invoke(data.Pending);
        UpdateRows(data.Items, keepRoleId);
        UpdateSelection();
        Next = data.More;
        Page = page;
        OnPropertyChanged(nameof(Previous));
        OnPropertyChanged(nameof(HasPages));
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

    [RelayCommand] private Task SearchAsync() => RunAsync(ct => LoadAsync(1,ct));
    [RelayCommand] private Task FirstAsync() => RunAsync(ct => LoadAsync(1,ct));
    [RelayCommand] private Task BackAsync() => RunAsync(ct => LoadAsync(Math.Max(1,Page-1),ct));
    [RelayCommand] private Task ForwardAsync() => RunAsync(ct => LoadAsync(Page+1,ct));
    [RelayCommand] private Task SelectAsync(string group) => RunAsync(async ct =>
    {
        if (!Allowed(group)) return;
        // Keep the current page intact until its replacement is ready, including on a failed request.
        ManagementPageData data;
        if (group == "news")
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
        Group = group;
        Query = "";
        ApplyPage(data, 1);
        foreach (var entry in previous) entry.Row.Cover?.Dispose();
    });

    [RelayCommand]
    private Task ActAsync(ManagementAction action) => RunAsync(async ct =>
    {
        var row = action.Row;
        var entry = Items.FirstOrDefault(x => x.Row == row);
        var changingRole = Super && Users && RoleTarget == row && RoleActions.Contains(action);
        if (entry == null || (!entry.Actions.Contains(action) && !changingRole)) return;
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
        var warn = action.Key switch { "approve" => L("verify"), "delete" => L("permanent"),
            "grantSuper" => L("superWarning"), _ => "" };
        var target = Users ? $"{row.Title} · UID {row.Id}" : row.Title;
        if (action.Key is not ("deprecate" or "unDeprecate") &&
            !await window.ShowConfirmMessageBoxAsync($"{action.Label} · {target}？\n{warn}")) return;
        CheckSession();
        var result = await TimingZoneService.CommunityAsync(new { manage = action.Key, id = row.Id, @ref = row.Ref }, ct);
        if (!changingRole) Status = result.GetProperty("result").GetString() ?? "";
        if (action.Key is "deprecate" or "unDeprecate")
        {
            Status = $"{row.Title} · {L(action.Key == "deprecate" ? "deprecated" : "visible")}";
            CommunityToolkit.Mvvm.DependencyInjection.Ioc.Default.GetService<IModCatalogService>()?.Invalidate();
        }
        await LoadAsync(Page,ct, changingRole ? row.Id : null);
    });

    private void OpenRoles(ManagementEntry entry)
    {
        var row = entry.Row;
        RoleTarget = row;
        RoleActions = [
            new(row.Roles?.Contains("reviewer") == true ? "revokeReviewer" : "grantReviewer", row),
            new(row.Roles?.Contains("admin") == true ? "revokeAdmin" : "grantAdmin", row),
            new("grantSuper", row)
        ];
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
        _life.Cancel();
        _life.Dispose();
        DraftImage?.Dispose();
        ClearRows();
        CancelTransfer();
        Status = "";
    }
}
