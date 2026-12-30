using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;
using MdModManager.Views;

namespace MdModManager.ViewModels;

public sealed record ModRevision(string State, string Version, string? Reason = null, string? DraftIntro = null, string? ReturnId = null, string? DraftName = null, string? ReviewId = null);

public sealed record ModAsset(string? Id, string Name, string Version, string Status, string? Description, ModRevision? Revision, string? Reason = null, string? Repository = null, string? ReturnId = null, bool Deprecated = false)
{
    public long PublishedAt { get; init; }
    public long UploadedAt { get; init; }
    public long DownloadCount { get; init; }
    public string? ReviewId { get; init; }
    public string? PendingRecord => Status == "pending" ? ReviewId : Updating ? Revision?.ReviewId : null;
    public string? RejectedRecord => Status == "rejected" ? ReturnId : Revision is { State: "rejected" } ? Revision.ReturnId : null;
    public bool ShowReturn => RejectedRecord != null || !string.IsNullOrEmpty(ReturnReason);
    public string? GitHubUrl => ModRepository.Normalize(Repository);
    public string? ReturnReason => Status == "rejected" ? Reason : Revision is { State: "rejected" } ? Revision.Reason : null;
    public string Title => Path.GetFileNameWithoutExtension(LegacyChartSource.DisplayModName(Name));
    public string DisplayVersion => "v" + Version.TrimStart('v', 'V');
    public string StateLabel => I18nService.Instance[ShowDeprecated ? "Mod_Deprecated" : "Mod_" + Status];
    public bool ShowDeprecated => Published && Deprecated;
    public bool ActiveRelease => Published && !Deprecated;
    public bool Published => Status == "approved";
    public bool Pending => Status == "pending" || Updating;
    public bool Updating => Revision?.State == "pending";
    public bool Withdrawn => Status == "withdrawn";
    public bool CanManage => (Published || Withdrawn) && Id is { Length: 64 } && Id.All(char.IsAsciiHexDigit);
    public bool CanUpdate => CanManage && !Updating;
    public bool CanRename => CanUpdate && !Name.Equals("BetterMD.dll", StringComparison.OrdinalIgnoreCase);
    public bool CanResubmit => Status == "rejected" && Id is { Length: 64 } && Id.All(char.IsAsciiHexDigit);
    public string VisibilityLabel => I18nService.Instance[Withdrawn ? "Mod_Restore" : "Assets_Remove"];
    public string RevisionLabel => Revision == null ? "" : Revision.DraftName != null
        ? I18nService.Instance[Updating ? "Mod_RenamePending" : "Mod_RenameRejected"] + " · " + LegacyChartSource.DisplayModName(Revision.DraftName) +
          (Revision.Version != Version ? " v" + Revision.Version : "") : Revision.DraftIntro != null
        ? I18nService.Instance[Updating ? "Mod_IntroPending" : "Mod_IntroRejected"] :
        string.Format(I18nService.Instance[Updating ? "Mod_UpdatePending" : "Mod_UpdateRejected"], Revision.Version);
}

public sealed partial class CreatorViewModel
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NoMods), nameof(VisibleMods), nameof(NoModMatches), nameof(PublishedMods), nameof(PendingMods))] private ModAsset[] _sharedMods = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(VisibleMods), nameof(NoModMatches))]
    private string _modQuery = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(VisibleMods))]
    private int _modSort;
    [RelayCommand] private void FilterMods() => OnPropertyChanged(nameof(VisibleMods));
    [RelayCommand]
    private void OpenModRepository(ModAsset item)
    {
        if (item.GitHubUrl is not { } url) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            Ioc.Default.GetRequiredService<INotificationService>().ShowFailure(I18nService.Instance["Mods_Link"], ex.Message);
        }
    }
    public ModAsset[] VisibleMods
    {
        get
        {
            var query = ModQuery.Trim();
            IEnumerable<ModAsset> list = SharedMods;
            if (query.Length != 0)
                list = list.Where(m => Helpers.SearchHelper.IsMatch($"{m.Name} {m.Version} {m.Description}", query, true));
            if (!Managing)
                list = list.OrderByDescending(m => ModSort == 1 ? m.DownloadCount : m.UploadedAt)
                    .ThenByDescending(m => m.UploadedAt).ThenBy(m => m.Name);
            return list.ToArray();
        }
    }
    public bool NoModMatches => SharedMods.Length > 0 && VisibleMods.Length == 0;
    public int PublishedMods => SharedMods.Count(m => m.ActiveRelease);
    public int PendingMods => SharedMods.Count(m => m.Pending);
    public bool NoMods => SharedMods.Length == 0 && !Busy && string.IsNullOrEmpty(Status);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowProfile))]
    private UploadPaneViewModel? _modEditor;
    private int _modSession;

    private async Task ReadModsAsync()
    {
        var session = TimingUploadPage.SessionVersion;
        var data = await TimingZoneService.ModWorksAsync(_profile ?? _anchor?.Id, _life.Token);
        if (!ModsSelected || _disposed || !Public && session != TimingUploadPage.SessionVersion) return;
        _modSession = session;
        var mods = data.GetProperty("works").Deserialize<ModAsset[]>(JsonSerializerOptions.Web) ?? [];
        // An approved mod can still carry a private update or intro review.
        SharedMods = Managing && !Public ? mods : mods
            .Where(m => m.Published)
            .Select(m => m with { Id = null, Revision = null, Reason = null, ReturnId = null })
            .ToArray();
        UpdateCategoryStats();
    }

    private bool IsCurrentMod(ModAsset item) => !_disposed && Managing && !Public && Login.Ready && ModsSelected &&
        ModEditor == null && _modSession == TimingUploadPage.SessionVersion && SharedMods.Contains(item);
    private bool OwnsMod(ModAsset item) => item.CanManage && IsCurrentMod(item);

    [RelayCommand]
    private Task ToggleModVisibilityAsync(ModAsset item) => RunAsync(async () =>
    {
        if (!OwnsMod(item) || (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow
                is not MainWindow window) return;
        var prompt = I18nService.Instance[item.Withdrawn ? "Mod_ConfirmRestore" : "Mod_ConfirmWithdraw"];
        if (!await window.ShowConfirmMessageBoxAsync(string.Format(prompt, item.Title, item.DisplayVersion)) ||
            !OwnsMod(item)) return;
        var result = await TimingZoneService.CommunityAsync(new
        {
            replay = item.Withdrawn ? "restoreMod" : "withdrawMod", id = item.Id
        }, _life.Token);
        if (!result.TryGetProperty("hidden", out var hidden) || hidden.GetBoolean() != item.Published)
            throw new InvalidDataException(I18nService.Instance["HubX_Error"]);
        Ioc.Default.GetService<IModCatalogService>()?.Invalidate();
        ZoneListCache.Clear(ZoneList.Mods);
        if (!OwnsMod(item)) return;
        SharedMods = SharedMods.Select(m => m == item
            ? m with { Status = item.Withdrawn ? "approved" : "withdrawn" } : m).ToArray();
        Ioc.Default.GetRequiredService<INotificationService>().ShowSuccess(
            string.Format(I18nService.Instance[item.Withdrawn ? "Mod_Restored" : "Mod_WithdrawnNotice"], item.Title));
    });

    [RelayCommand]
    private Task DownloadProfileModAsync(ModAsset item) => RunAsync(async () =>
    {
        if (!Public || Managing || !ModsSelected || !item.Published || !SharedMods.Contains(item)) return;
        Status = string.Format(I18nService.Instance["Mod_Downloading"], item.Title);
        await Ioc.Default.GetRequiredService<ModManagerViewModel>().DownloadProfileModAsync(item, _life.Token);
        Status = "";
    });

    [RelayCommand]
    private Task EditModIntroAsync(ModAsset item) => EditModTextAsync(item, false);

    [RelayCommand]
    private Task RenameModAsync(ModAsset item) => EditModTextAsync(item, true);

    private Task EditModTextAsync(ModAsset item, bool rename) => RunAsync(async () =>
    {
        if (!OwnsMod(item) || !item.CanUpdate ||
            (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow
                is not MainWindow window) return;
        var published = false;
        var dialog = new ModIntroDialog(item, async description =>
        {
            if (!OwnsMod(item)) throw new InvalidOperationException(I18nService.Instance["HubX_Login"]);
            var result = await TimingZoneService.CommunityAsync(new
            {
                replay = rename ? "renameMod" : "editModIntro", id = item.Id,
                filename = rename ? description + ".dll" : null, description = rename ? null : description
            }, _life.Token);
            published = result.TryGetProperty("published", out var live) && live.GetBoolean();
            if (published)
            {
                ZoneListCache.Clear(ZoneList.Mods);
                Ioc.Default.GetService<IModCatalogService>()?.Invalidate();
                return;
            }
            if (!result.TryGetProperty("pending", out var pending) || !pending.GetBoolean())
                throw new InvalidOperationException(I18nService.Instance["HubX_Error"]);
            ZoneListCache.Clear(ZoneList.Mods);
            if (!OwnsMod(item)) return;
            SharedMods = SharedMods.Select(m => m == item
                ? m with { Revision = new ModRevision("pending", item.Version,
                    DraftIntro: rename ? null : description, DraftName: rename ? description + ".dll" : null,
                    ReviewId: result.TryGetProperty("reviewId", out var review) ? review.GetString() : null) } : m).ToArray();
        }, rename);
        if (await dialog.ShowDialog<bool>(window) && !_disposed)
        {
            Ioc.Default.GetRequiredService<INotificationService>().ShowSuccess(I18nService.Instance[
                published ? "Mod_ChangesLive" : rename ? "Mod_RenamePending" : "Mod_IntroPending"]);
            if (published && OwnsMod(item)) await ReadModsAsync();
        }
    });

    [RelayCommand]
    private void EditMod(ModAsset item)
    {
        if (Busy || !IsCurrentMod(item) || !(item.CanUpdate || item.CanResubmit)) return;
        // A mistaken new submission may actually belong to an existing release.
        var target = item.CanResubmit ? SharedMods.FirstOrDefault(m => m.CanManage &&
            string.Equals(m.Name, item.Name, StringComparison.OrdinalIgnoreCase)) : item;
        if (target?.Updating == true)
        {
            Status = target.RevisionLabel;
            return;
        }
        Status = "";
        ModEditor = new UploadPaneViewModel
        {
            IsMod = true, UpdateTarget = target, RetryName = target == null ? item.Name : null,
            ModDescription = item.Description ?? target?.Description ?? "",
            Repository = item.GitHubUrl ?? target?.GitHubUrl ?? "",
            EndUpdate = EndModUpdateAsync
        };
    }

    private void CloseModEditor()
    {
        ModEditor?.Dispose();
        ModEditor = null;
    }

    private async Task EndModUpdateAsync(bool submitted, bool published)
    {
        var updating = ModEditor?.UpdatingMod == true;
        CloseModEditor();
        if (!submitted || _disposed || !Managing || !ModsSelected || _modSession != TimingUploadPage.SessionVersion) return;
        await RunAsync(async () =>
        {
            await ReadModsAsync();
            if (!_disposed && ModsSelected) Status = I18nService.Instance[
                published ? "Mod_PublishedDirectly" : updating ? "Mod_UpdateSubmitted" : "Mod_Submitted"];
        });
    }
}
