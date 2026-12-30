using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Net.Http;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Helpers;
using MdModManager.Models;
using MdModManager.Services;
using MdModManager.Views;

namespace MdModManager.ViewModels;

public partial class ModManagerViewModel : ObservableObject
{
    private readonly IModCatalogService _catalogService;
    private readonly ILocalModService _localModService;
    private readonly IConfigService _configService;
    private readonly INotificationService _notificationService;
    private readonly ModStagingService _stagingService;
    private readonly INavigationService _navigationService;

    // 后台定时器：检测游戏进程，游戏关闭后自动将暂存文件移入 Mods 文件夹
    private Timer? _stagingWatcherTimer;

    [ObservableProperty]
    private ObservableCollection<LocalMod> _mods = new();

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _isDownloadPage;

    [ObservableProperty]
    private string _searchText = "";

    public bool IsLocalListEmpty => !IsDownloadPage && _allLocalMods.Count == 0;

    [ObservableProperty]
    private bool _isModsFolderMissing = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModCountLabel))]
    private int _modCount = 0;
    public string ModCountLabel => string.Format(I18nService.Instance["List_Mods"], ModCount);

    public bool ShowDismissUpdateNoticeButton => !IsDownloadPage && _allLocalMods.Any(m =>
        m.CanUpdate && !m.IsPendingDelete && !(_configService.Config.DismissedUpdateKeys?.Contains(DismissKey(m)) ?? false));

    // 生成“不再提醒”的 key：mod 名 + 远端版本
    private static string DismissKey(LocalMod m) =>
        ModUpdateCandidate.CreateDismissKey(m.Name, m.RemoteInfo?.Version ?? "");

    private List<LocalMod> _allLocalMods = new();
    internal IReadOnlyList<LocalMod> LocalMods => _allLocalMods;
    private List<LocalMod> _allRemoteMods = new();
    [ObservableProperty] private bool _hasModUpdates;
    private int _badgeRevision;

    internal void SetUpdateBadge(IEnumerable<LocalMod> mods)
    {
        ++_badgeRevision;
        HasModUpdates = mods.Any(m => m.CanUpdate && !_pendingDeletePaths.Contains(m.FilePath));
    }

    // 首页只读检查，不初始化模组页面，也不启动暂存监视器。
    internal async Task<IReadOnlyList<LocalMod>> RefreshUpdateBadgeAsync()
    {
        var revision = ++_badgeRevision;
        var gamePath = _configService.Config.GamePath;
        if (string.IsNullOrWhiteSpace(gamePath) || !Directory.Exists(Path.Combine(gamePath, "Mods")))
        {
            HasModUpdates = false;
            return [];
        }
        try
        {
            var catalog = await _catalogService.GetModsAsync();
            if (catalog.Count == 0 || revision != _badgeRevision) return [];
            var staging = _stagingService.GetStagingPath(gamePath);
            var mods = await Task.Run(() => _localModService.GetLocalMods(catalog, staging));
            if (revision != _badgeRevision || gamePath != _configService.Config.GamePath) return [];
            SetUpdateBadge(mods);
            return mods;
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("ModUpdates", ex.GetType().Name);
            return [];
        }
    }
    // 当前游戏版本（用于兼容性判断），空串表示未读取到
    private string _gameVersion = string.Empty;

    // 游戏运行时请求删除的 mod 文件路径集合，游戏关闭后执行实际删除
    private readonly HashSet<string> _pendingDeletePaths = new(StringComparer.OrdinalIgnoreCase);

    internal bool UpdatingBetterMd { get; set; }
    internal bool HasPendingBetterMdChange(string game) =>
        _pendingDeletePaths.Contains(Path.Combine(game, "Mods", "BetterMD.dll")) ||
        _allLocalMods.Concat(_allRemoteMods).Any(m => m.IsDownloading &&
            m.FileName.Equals("BetterMD.dll", StringComparison.OrdinalIgnoreCase));

    private bool UpdatingFromGame(string name) => UpdatingBetterMd &&
        string.Equals(name, "BetterMD.dll", StringComparison.OrdinalIgnoreCase);

    public ModManagerViewModel(
        IModCatalogService catalogService,
        ILocalModService localModService,
        IConfigService configService,
        INotificationService notificationService,
        ModStagingService stagingService,
        INavigationService navigationService)
    {
        _catalogService = catalogService;
        _localModService = localModService;
        _configService = configService;
        _notificationService = notificationService;
        _stagingService = stagingService;
        _navigationService = navigationService;
    }

    // ─── 游戏进程检测 ────────────────────────────────────────────────────────────
    private static bool IsGameRunning()
    {
        try
        {
            return Process.GetProcessesByName("MuseDash")
                .Any(p => !p.HasExited && p.Id != Environment.ProcessId);
        }
        catch
        {
            return false;
        }
    }

    // ─── 后台定时器：每 2 秒检测游戏是否结束，结束后自动迁移暂存文件 ───────────
    private void StartStagingWatcher()
    {
        _stagingWatcherTimer?.Dispose();
        _stagingWatcherTimer = new Timer(async _ => await OnStagingWatcherTickAsync(), null,
            TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    private bool _wasGameRunning = false;

    private async Task OnStagingWatcherTickAsync()
    {
        var gamePath = _configService.Config.GamePath;
        if (string.IsNullOrEmpty(gamePath)) return;

        bool running = IsGameRunning();

        // 游戏刚刚关闭，且暂存目录有文件 → 执行迁移
        if (_wasGameRunning && !running)
        {
            await FlushStagingToModsAsync(gamePath);
        }

        _wasGameRunning = running;
        _stagingService.Refresh(gamePath);
    }

    private async Task FlushStagingToModsAsync(string gamePath)
    {
        var stagingPath = _stagingService.GetStagingPath(gamePath);
        var modsPath = System.IO.Path.Combine(gamePath, "Mods");

        // 1. 迁移暂存文件
        int moved = 0;
        if (System.IO.Directory.Exists(stagingPath))
        {
            System.IO.Directory.CreateDirectory(modsPath);
            foreach (var file in System.IO.Directory.GetFiles(stagingPath, "*.dll"))
            {
                try
                {
                    var dest = System.IO.Path.Combine(modsPath, System.IO.Path.GetFileName(file));
                    await Task.Run(() => System.IO.File.Move(file, dest, overwrite: true));
                    moved++;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[ModStaging] 迁移文件 {file} 失败: {ex.Message}");
                }
            }
        }

        // 2. 执行待删除的 mod
        int deleted = 0;
        var toDelete = _pendingDeletePaths.ToList();
        foreach (var path in toDelete)
        {
            try
            {
                if (System.IO.File.Exists(path))
                {
                    await Task.Run(() => System.IO.File.Delete(path));
                    deleted++;
                }
                _pendingDeletePaths.Remove(path);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ModStaging] 删除文件 {path} 失败: {ex.Message}");
            }
        }

        _stagingService.Refresh(gamePath);

        if (moved > 0 || deleted > 0)
        {
            var parts = new List<string>();
            if (moved > 0) parts.Add($"{moved} 个暂存 Mod 已安装");
            if (deleted > 0) parts.Add($"{deleted} 个 Mod 已删除");
            _notificationService.ShowSuccess(string.Join("，", parts) + "！");
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(async () =>
                await InitializeAsync());
        }
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default) => await InitializeAsync(false, cancellationToken);
    
    public Task InitializeAsync(bool forceRefresh, CancellationToken cancellationToken = default) =>
        LoadModsAsync(forceRefresh, cancellationToken);

    private async Task LoadModsAsync(bool forceRefresh, CancellationToken cancellationToken, List<ModInfo>? profileCatalog = null)
    {
        IsLoading = true;
        try
        {
            if (profileCatalog == null)
                await Views.NoticePanel.TipsAsync(_configService, Views.NoticePanel.Guide.Mods);
            // 读取游戏版本（用于兼容性判断），失败时为空串（所有 mod 视为兼容）
            var gamePath = _configService.Config.GamePath;
            
            // 初始化 / 刷新暂存文件夹状态，并启动后台游戏检测定时器
            if (!string.IsNullOrEmpty(gamePath))
            {
                _stagingService.EnsureAndRefresh(gamePath);
                StartStagingWatcher();
            }

            // 检查 Mods 文件夹是否存在
            if (!string.IsNullOrEmpty(gamePath))
            {
                var modsPath = System.IO.Path.Combine(gamePath, "Mods");
                IsModsFolderMissing = !System.IO.Directory.Exists(modsPath);
            }
            else
            {
                IsModsFolderMissing = true;
            }

            _gameVersion = string.IsNullOrEmpty(gamePath)
                ? string.Empty
                : await _localModService.ReadGameVersionAsync(gamePath);

            Console.WriteLine($"[兼容性] 游戏路径: {gamePath}");
            Console.WriteLine($"[兼容性] 读取到的游戏版本: '{_gameVersion}'");

            var remoteMods = profileCatalog ?? await _catalogService.GetModsAsync(forceRefresh, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            // 把暂存文件夹路径传给 GetLocalMods，一次调用同时扫描 Mods/ 和 Mods_Staging/
            var stagingFolder = string.IsNullOrEmpty(gamePath)
                ? null
                : _stagingService.GetStagingPath(gamePath);
            _allLocalMods = _localModService.GetLocalMods(remoteMods, stagingFolder);

            // 标记本地列表的兼容性与检测配置文件
            var userDataPath = string.IsNullOrEmpty(gamePath) ? null : Path.Combine(gamePath, "UserData");
            var betterMdActive = BetterMdConflictService.HasActiveBetterMd(_allLocalMods);
            foreach (var m in _allLocalMods)
            {
                var gv = m.RemoteInfo?.GameVersion;
                m.IsIncompatible = (betterMdActive && m.ConflictsWithBetterMd) || (!string.IsNullOrEmpty(_gameVersion)
                    && !string.IsNullOrEmpty(gv)
                    && gv != "*"
                    && gv != _gameVersion);
                m.IsDeprecated = m.RemoteInfo?.Deprecated == true;

                // 检测配置文件 (UserData/*.cfg 或 UserData/*.xml 或 UserData/[ModName]/)
                if (userDataPath != null && Directory.Exists(userDataPath))
                {
                    var nameWithoutExt = Path.GetFileNameWithoutExtension(m.FileName);
                    var cfgPath = Path.Combine(userDataPath, nameWithoutExt + ".cfg");
                    if (!File.Exists(cfgPath)) cfgPath = Path.Combine(userDataPath, nameWithoutExt + ".xml");

                    if (File.Exists(cfgPath))
                    {
                        m.ConfigFilePath = cfgPath;
                    }
                    else
                    {
                        // 尝试寻找同名文件夹
                        var folderPath = Path.Combine(userDataPath, nameWithoutExt);
                        if (Directory.Exists(folderPath))
                        {
                            m.ConfigFilePath = folderPath;
                        }
                    }
                }
            }

            // 将待删除的条目标记为 IsPendingDelete（用于 UI 红色显示）
            foreach (var m in _allLocalMods)
            {
                if (!string.IsNullOrEmpty(m.FilePath) &&
                    _pendingDeletePaths.Contains(m.FilePath))
                {
                    m.IsPendingDelete = true;
                }
            }


            var installed = _allLocalMods.Where(m => !m.IsPendingDelete)
                .GroupBy(m => m.FileName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            if (remoteMods.Count > 0 || _allLocalMods.Count == 0)
                SetUpdateBadge(_allLocalMods);

            // 构建远端列表，并标记安装状态、版本和兼容性
            _allRemoteMods = remoteMods.Select(r =>
            {
                bool isInstalled = installed.TryGetValue(r.FileName, out var localMod) && IsModMatch(localMod, r);
                if (r.PreviousFiles.Length != 0)
                {
                    localMod = installed.Values.FirstOrDefault(m => m.RemoteInfo == r);
                    isInstalled = localMod != null;
                }
                bool isIncompatible = !string.IsNullOrEmpty(_gameVersion)
                    && r.GameVersion != "*"
                    && r.GameVersion != _gameVersion;
                return new LocalMod
                {
                    Name = r.Name,
                    Version = r.Version,
                    Author = r.Author,
                    FilePath = "",
                    IsDisabled = false,
                    RemoteInfo = r,
                    IsLocallyInstalled = isInstalled,
                    LocalInstalledVersion = isInstalled ? localMod!.StagedVersion ?? localMod.Version.Replace(" (暂存)", "") : null,
                    IsStaged = isInstalled && (localMod!.IsStaged || localMod.StagedVersion != null),
                    IsIncompatible = isIncompatible,
                    IsDeprecated = r.Deprecated == true
                };
            }).ToList();


            var incompatibleRemote = _allRemoteMods.Where(m => m.IsIncompatible).ToList();
            Console.WriteLine($"[兼容性] 下载列表不兼容 mod 数量: {incompatibleRemote.Count}");
            foreach (var m in incompatibleRemote)
                Console.WriteLine($"[兼容性]   - {m.Name} (gameVersion={m.RemoteInfo?.GameVersion})");

            RefreshList();
        }
        catch (OperationCanceledException) when (profileCatalog == null)
        {
            // Navigation cancelled this request.
        }
        catch (Exception ex) when (profileCatalog == null)
        {
            Console.WriteLine($"[ModManagerViewModel] InitializeAsync 异常: {ex}");
        }
        finally
        {
            if (profileCatalog != null || !cancellationToken.IsCancellationRequested) IsLoading = false;
        }
    }

    partial void OnSearchTextChanged(string value) => RefreshList();

    partial void OnIsDownloadPageChanged(bool value)
    {
        if (SearchText.Length == 0) RefreshList();
        else SearchText = string.Empty;
    }

    /// <summary>当前列表无数据时为 true，用于 AXAML 控制列表区中央"空状态"面板的显示</summary>
    public bool IsListEmpty => ModCount == 0;


    internal bool FocusSharedMod(string id)
    {
        var target = _allRemoteMods.FirstOrDefault(m => SharedResource.From(m)?.Id == id);
        if (target == null) return false;
        SearchText = "";
        foreach (var row in _allRemoteMods) row.IsHighlighted = row == target;
        target.Expand();
        RefreshList();
        return true;
    }

    public void FocusDownloadMod(string modName)
    {
        if (string.IsNullOrWhiteSpace(modName)) return;

        if (!IsDownloadPage) return;
        SearchText = string.Empty;

        foreach (var mod in _allRemoteMods.Concat(_allLocalMods))
        {
            mod.IsHighlighted = false;
        }

        var target = _allRemoteMods.FirstOrDefault(m =>
            m.Name.Equals(modName, StringComparison.OrdinalIgnoreCase) ||
            m.FileName.Equals(modName, StringComparison.OrdinalIgnoreCase) ||
            System.IO.Path.GetFileNameWithoutExtension(m.FileName).Equals(modName, StringComparison.OrdinalIgnoreCase));

        if (target == null)
        {
            RefreshList();
            return;
        }

        target.IsHighlighted = true;
        target.Expand();
        RefreshList();
    }

    /// <summary>
    /// 判断本地 mod 和远端 mod 是否为同一个 mod。
    /// 文件名相同不代表是同一个 mod（可能是 fork 版本覆盖了同名文件）。
    /// 判断标准：名字规范化后一致（去掉空格和下划线，不区分大小写）。
    /// 注意：不用作者重叠来判断，因为 fork mod 往往与原版共享部分作者。
    /// </summary>
    private static bool IsModMatch(LocalMod local, ModInfo remote)
    {
        // 名字规范化：去掉空格和下划线，转小写，再比较
        static string NormName(string s) => s.Replace(" ", "").Replace("_", "").ToLowerInvariant();
        return NormName(local.Name) == NormName(remote.Name);
    }

    private IDisposable? _promotionExpiry;

    internal static IOrderedEnumerable<LocalMod> RankDownloads(IEnumerable<LocalMod> mods)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return mods.OrderByDescending(m => m.IsRequired)
            .ThenBy(m => m.IsDeprecated)
            .ThenByDescending(m => m.PromotionTime(now))
            .ThenByDescending(m => m.RemoteInfo?.DownloadCount ?? -1)
            .ThenBy(m => m.IsIncompatible);
    }

    [RelayCommand]
    private void RefreshList()
    {
        IEnumerable<LocalMod> sourceList = IsDownloadPage
            ? RankDownloads(_allRemoteMods)
            : _allLocalMods.OrderByDescending(m => m.CanUpdate);
        OnPropertyChanged(nameof(IsLocalListEmpty));

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var enableFuzzy = _configService.Config.EnableFuzzySearch;
            sourceList = sourceList.Where(m =>
                SearchHelper.IsMatch(m.Name, SearchText, enableFuzzy) ||
                (m.RemoteInfo is { PreviousFiles.Length: > 0 } remote &&
                    (SearchHelper.IsMatch(remote.Name, SearchText, enableFuzzy) ||
                     remote.PreviousFiles.Any(p => SearchHelper.IsMatch(p.Name, SearchText, enableFuzzy)
                        || SearchHelper.IsMatch(p.FileName, SearchText, enableFuzzy)))) ||
                SearchHelper.IsMatch(m.Author, SearchText, enableFuzzy) ||
                m.MatchesDescription(SearchText, enableFuzzy) ||
                (IsDownloadPage && m.RemoteInfo?.Uploader is { } name && SearchHelper.IsMatch(name, SearchText, enableFuzzy))
            );
        }

        Mods = new ObservableCollection<LocalMod>(sourceList.ToList());
        _promotionExpiry?.Dispose();
        _promotionExpiry = null;
        if (IsDownloadPage)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var first = Mods.Select(m => m.PromotionTime(now)).Where(t => t > 0).DefaultIfEmpty().Min();
            if (first > 0)
                _promotionExpiry = Avalonia.Threading.DispatcherTimer.RunOnce(RefreshList,
                    TimeSpan.FromSeconds(first + LocalMod.PromotionSeconds - now));
        }
        ModCount = Mods.Count;
        // ModCount 改变时同步通知 IsListEmpty，驱动空状态面板的显示/隐藏
        OnPropertyChanged(nameof(IsListEmpty));
        OnPropertyChanged(nameof(ShowDismissUpdateNoticeButton));
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchText = string.Empty;
    }


    [RelayCommand]
    private void OpenFolder()
    {
        var gamePath = _configService.Config.GamePath;
        if (string.IsNullOrEmpty(gamePath))
        {
            _notificationService.ShowFailure(I18nService.Instance["Mods_Open"], I18nService.Instance["Mods_NoPath"]);
            return;
        }

        var modsFolderPath = System.IO.Path.Combine(gamePath, "Mods");
        if (!System.IO.Directory.Exists(modsFolderPath))
        {
            _notificationService.ShowFailure(I18nService.Instance["Mods_Open"], I18nService.Instance["Mods_NoFolder"]);
            return;
        }

        try
        {
            ProcessHelper.OpenFolder(modsFolderPath);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ModManagerViewModel] OpenFolder 操作异常: {ex}");
            _notificationService.ShowFailure(I18nService.Instance["Mods_Open"], ex.Message);
        }
    }

    /// <summary>
    /// "不再提醒"按鈕命令：将当前更新列表中所有 mod 的当前远端版本加入已关闭集合。
    /// 如果这些 mod 未来又出了新版本，对应的 key 不同，会自动重新提醒。
    /// </summary>
    [RelayCommand]
    private void DismissUpdateNotice()
    {
        // 将当前列表中所有有更新的 mod+版本加入已关闭集合
        var config = _configService.Config;
        config.DismissedUpdateKeys ??= new System.Collections.Generic.List<string>();
        foreach (var mod in _allLocalMods.Where(m => m.HasUpdate))
        {
            var key = DismissKey(mod);
            if (!config.DismissedUpdateKeys.Contains(key))
            {
                config.DismissedUpdateKeys.Add(key);
            }
        }
        _configService.SaveAsync();
        
        OnPropertyChanged(nameof(ShowDismissUpdateNoticeButton));
    }

    [RelayCommand]
    private async Task ToggleModAsync(LocalMod mod)
    {
        if (UpdatingFromGame(mod.FileName)) return;
        if (IsDownloadPage || mod.IsDownloading || string.IsNullOrEmpty(mod.FilePath)) return;

        try
        {
            if (mod.IsDisabled)
                await _localModService.EnableModAsync(mod);
            else
                await _localModService.DisableModAsync(mod);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ModManagerViewModel] ToggleModAsync({mod.Name}) 操作异常: {ex}");
            _notificationService.ShowFailure(I18nService.Instance["Main_ActionError"], ex.Message);
        }

        await InitializeAsync();
    }

    [RelayCommand]
    private async Task DeleteModAsync(LocalMod mod)
    {
        if (UpdatingFromGame(mod.FileName)) return;
        if (IsDownloadPage || mod.IsDownloading || string.IsNullOrEmpty(mod.FilePath)) return;
        try
        {
            if (IsGameRunning() && !mod.IsStaged)
            {
                // 游戏运行中且非暂存 Mod → 标记为待删除，游戏关闭后自动删除的
                _pendingDeletePaths.Add(mod.FilePath);
                _stagingService.Refresh(_configService.Config.GamePath);
                _notificationService.ShowSuccess(I18nService.Instance["Mods_PendingDelete"]);
                await InitializeAsync();
            }
            else
            {
                // 游戏未运行，或是暂存 Mod（未被游戏加载锁定） → 直接删除
                await _localModService.DeleteModAsync(mod);
                _notificationService.ShowSuccess(I18nService.Instance["Mods_Deleted"]);
                
                if (mod.IsStaged)
                {
                    _stagingService.Refresh(_configService.Config.GamePath);
                }
                
                await InitializeAsync();
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ModManagerViewModel] DeleteModAsync({mod.Name}) 操作异常: {ex}");
            _notificationService.ShowFailure(I18nService.Instance["Mods_DeleteError"], ex.Message);
        }
    }

    internal async Task DownloadProfileModAsync(ModAsset item, CancellationToken ct)
    {
        // 公开主页没有文件摘要，只使用已验证目录中的同文件、同版本条目。
        bool Matches(ModInfo mod) => mod.FileName.Equals(item.Name, StringComparison.OrdinalIgnoreCase)
            && mod.Version == item.Version && mod.SHA256.Length == 64;
        var catalog = await _catalogService.GetModsAsync(cancellationToken: ct);
        if (!catalog.Any(Matches)) catalog = await _catalogService.GetModsAsync(true, ct);
        ct.ThrowIfCancellationRequested();
        var remote = catalog.FirstOrDefault(Matches) ?? throw new InvalidDataException(I18nService.Instance["Mod_Unavailable"]);
        ModDelivery.Reference("Mods/" + remote.FileName, remote.SHA256);
        await LoadModsAsync(false, ct, catalog);
        ct.ThrowIfCancellationRequested();
        var card = _allRemoteMods.First(m => m.RemoteInfo == remote);
        await PerformDownloadAsync(remote, localMod: card, fromProfile: true);
    }

    [RelayCommand]
    public async Task DownloadModAsync(LocalMod mod)
    {
        if (mod.RemoteInfo == null || mod.IsDownloading) return;
        await PerformDownloadAsync(mod.RemoteInfo, isUpdate: mod.DownloadListHasUpdate && mod.RemoteInfo.PreviousFiles.Length != 0, localMod: mod);
    }

    [RelayCommand]
    private async Task UpdateModAsync(LocalMod mod)
    {
        if (IsDownloadPage || !mod.CanUpdate || mod.IsPendingDelete || mod.IsDownloading || mod.RemoteInfo == null) return;
        await PerformDownloadAsync(mod.RemoteInfo, isUpdate: true, localMod: mod);
    }

    /// <summary>打开 Mod 详情页</summary>
    [RelayCommand]
    private void OpenHomePage(LocalMod mod)
    {
        var homePage = mod.RemoteInfo?.HomePage;
        if (!mod.HasRepository || string.IsNullOrWhiteSpace(homePage))
        {
            _notificationService.ShowFailure(I18nService.Instance["Mods_Link"], I18nService.Instance["Mods_Repo"]);
            return;
        }

        try { Process.Start(new ProcessStartInfo(homePage) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            Console.WriteLine($"[ModManagerViewModel] OpenHomePage({mod.Name}) 操作异常: {ex}");
            _notificationService.ShowFailure("", ex.Message);
        }
    }

    /// <summary>
    /// 导入本地 Mod 文件 (.dll) 到游戏的 Mods 目录（游戏运行时暂存）
    /// </summary>
    /// <param name="sourcePath">源文件路径</param>
    public async Task ImportModFileAsync(string sourcePath)
    {
        if (UpdatingFromGame(Path.GetFileName(sourcePath))) return;
        try
        {
            var gamePath = _configService.Config.GamePath;
            if (string.IsNullOrEmpty(gamePath))
            {
                _notificationService.ShowFailure(I18nService.Instance["Import_Failed"], I18nService.Instance["Mods_NoPath"]);
                return;
            }

            var fileName = System.IO.Path.GetFileName(sourcePath);

            if (IsGameRunning())
            {
                // 游戏运行中 → 放入暂存文件夹
                var stagingPath = _stagingService.GetStagingPath(gamePath);
                System.IO.Directory.CreateDirectory(stagingPath);
                var targetPath = System.IO.Path.Combine(stagingPath, fileName);
                await Task.Run(() => System.IO.File.Copy(sourcePath, targetPath, true));
                _stagingService.Refresh(gamePath);
                _notificationService.ShowSuccess(I18nService.Instance["Mods_Pending"]);
            }
            else
            {
                // 游戏未运行 → 直接复制到 Mods 文件夹
                var modsFolderPath = System.IO.Path.Combine(gamePath, "Mods");
                System.IO.Directory.CreateDirectory(modsFolderPath);
                var targetPath = System.IO.Path.Combine(modsFolderPath, fileName);
                await Task.Run(() => System.IO.File.Copy(sourcePath, targetPath, true));
                _notificationService.ShowSuccess(I18nService.Instance["Mods_Import"]);
            }
            
            // 重新初始化以刷新列表
            await InitializeAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ModManagerViewModel] ImportModFileAsync({sourcePath}) 操作异常: {ex}");
            _notificationService.ShowFailure(I18nService.Instance["Import_Failed"], ex.Message);
        }
    }

    [RelayCommand]
    private void OpenModConfig(LocalMod mod)
    {
        if (string.IsNullOrEmpty(mod.ConfigFilePath) || (!File.Exists(mod.ConfigFilePath) && !Directory.Exists(mod.ConfigFilePath)))
        {
            _notificationService.ShowFailure(I18nService.Instance["Mods_Link"], I18nService.Instance["Mods_Find"]);
            return;
        }

        _navigationService.RequestNavigateToConfig(mod.ConfigFilePath);
    }

    private bool IsDotNet6Installed()
    {
        return DotNetRuntimeHelper.IsDotNet6Installed();
    }

    private async Task PerformDownloadAsync(ModInfo remoteInfo, bool isUpdate = false, LocalMod? localMod = null, bool fromProfile = false)
    {
        var fileName = ResolveDownloadFileName(remoteInfo, "Mods");

        if (string.IsNullOrEmpty(fileName) || UpdatingFromGame(fileName)) return;

        if (!IsDotNet6Installed())
        {
            var mainWindow = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop ? desktop.MainWindow as MainWindow : null;
            if (mainWindow != null)
            {
                await mainWindow.ShowMessageBoxAsync(MdModManager.Services.I18nService.Instance["Str_404"] ?? "请先安装.net6环境！");
                return;
            }
        }


        var gamePath = _configService.Config.GamePath;
        if (string.IsNullOrEmpty(gamePath))
        {
            _notificationService.ShowFailure(remoteInfo.Name, I18nService.Instance["Mods_NoPath"]);
            return;
        }

        bool gameRunning = IsGameRunning();

        if (localMod != null)
        {
            localMod.IsDownloading = true; // 标记下载状态
        }

        try
        {
            using var client = HttpHelper.CreateOptimizedClient(TimeSpan.FromSeconds(30));
            var catalog = _allRemoteMods.Select(m => m.RemoteInfo).OfType<ModInfo>().ToList();
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (remoteInfo.Source == ModInfo.MirrorSource)
                    {
                        if (remoteInfo.SHA256.Length != 64) throw new ModCatalogChangedException();
                        ModDelivery.Reference("Mods/" + fileName, remoteInfo.SHA256);
                    }
                    var visitedMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { fileName };
                    var visitedLibs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    int modCount = await InstallModDependenciesAsync(remoteInfo, gamePath, gameRunning, client, visitedMods, visitedLibs, catalog);
                    int libCount = await InstallLibDependenciesAsync(remoteInfo, gamePath, client, visitedLibs);
                    bool stageMod = gameRunning && !(isUpdate && localMod?.IsDisabled == true);
                    await DownloadModFileAsync(remoteInfo, fileName, gamePath, stageMod, client, isUpdate, localMod);
                    ShowDownloadSuccess(isUpdate, stageMod, modCount, libCount);
                    break;
                }
                catch (ModCatalogChangedException) when (attempt == 0 && !fromProfile && remoteInfo.Source == ModInfo.MirrorSource)
                {
                    // 发布新版后旧授权可能已失效。只能重新匹配同名、同作者、同文件的模组。
                    catalog = await _catalogService.GetModsAsync(requireOnline: true);
                    var current = catalog.SingleOrDefault(m => m.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase)
                        && m.Name == remoteInfo.Name && m.Author == remoteInfo.Author && m.Source == ModInfo.MirrorSource);
                    if (current == null || current.SHA256 == remoteInfo.SHA256 ||
                        current.Deprecated == true && remoteInfo.Deprecated != true ||
                        remoteInfo.SHA256.Length == 64 && !LocalMod.IsNewer(current.Version, remoteInfo.Version)) throw;
                    remoteInfo = current;
                }
            }
            if (fromProfile || IsDownloadPage) _ = RefreshUpdateBadgeAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ModManagerViewModel] PerformDownloadAsync({remoteInfo.Name}) 操作异常: {ex}");
            _notificationService.ShowFailure(remoteInfo.Name, ex.Message);
        }
        finally
        {
            if (localMod != null)
            {
                localMod.IsDownloading = false; // 恢复下载状态
            }
        }

        if (fromProfile) RefreshList();
        else if (!IsDownloadPage) await InitializeAsync();
        else
        {
            // Keep the same cards and search results while moving newly popular mods.
            var ranked = RankDownloads(Mods).ToArray();
            for (int i = 0; i < ranked.Length; i++)
                if (Mods[i] != ranked[i]) Mods.Move(Mods.IndexOf(ranked[i]), i);
        }
    }

    private async Task<int> InstallModDependenciesAsync(
        ModInfo remoteInfo,
        string gamePath,
        bool gameRunning,
        HttpClient client,
        HashSet<string> visitedMods,
        HashSet<string> visitedLibs,
        IReadOnlyList<ModInfo> catalog)
    {
        int installedCount = 0;

        foreach (var dependencyName in remoteInfo.DependentMods.Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var dependencyInfo = ResolveModDependency(dependencyName, catalog);
            var dependencyFileName = ResolveDownloadFileName(dependencyInfo, "Mods");
            if (string.IsNullOrEmpty(dependencyFileName)) continue;

            if (!visitedMods.Add(dependencyFileName)) continue;

            installedCount += await InstallModDependenciesAsync(dependencyInfo, gamePath, gameRunning, client, visitedMods, visitedLibs, catalog);
            installedCount += await InstallLibDependenciesAsync(dependencyInfo, gamePath, client, visitedLibs);

            if (IsModDependencySatisfied(dependencyInfo, dependencyFileName)) continue;

            await DownloadModFileAsync(dependencyInfo, dependencyFileName, gamePath, gameRunning, client, isUpdate: false, localMod: null);
            installedCount++;
        }

        return installedCount;
    }

    private async Task<int> InstallLibDependenciesAsync(
        ModInfo remoteInfo,
        string gamePath,
        HttpClient client,
        HashSet<string> visitedLibs)
    {
        int installedCount = 0;

        foreach (var dependency in remoteInfo.DependentLibs.Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var fileName = ResolveDependencyFileName(dependency, "UserLibs");
            if (string.IsNullOrEmpty(fileName)) continue;
            if (!visitedLibs.Add(fileName)) continue;

            var downloadUrl = ResolveDownloadReference(dependency, "Mods", remoteInfo.Source);
            var targetPath = System.IO.Path.Combine(gamePath, "UserLibs", fileName);
            await DownloadFileAsync(client, downloadUrl, targetPath);
            installedCount++;
        }

        return installedCount;
    }

    private async Task DownloadModFileAsync(
        ModInfo remoteInfo,
        string fileName,
        string gamePath,
        bool gameRunning,
        HttpClient client,
        bool isUpdate,
        LocalMod? localMod)
    {
        var downloadUrl = BuildDownloadUrl(remoteInfo, fileName, "Mods");
        if (remoteInfo.PreviousFiles.Length != 0)
        {
            if (gameRunning) throw new IOException(I18nService.Instance["Mod_RenameClose"]);
            if (isUpdate && string.IsNullOrEmpty(localMod?.FilePath))
                localMod = _allLocalMods.FirstOrDefault(m => m.CanUpdate && m.RemoteInfo == remoteInfo)
                    ?? throw new IOException(I18nService.Instance["Mod_RenameConflict"]);
            var downloads = await ModMigration.InstallAsync(client, downloadUrl, gamePath, fileName, remoteInfo.SHA256,
                remoteInfo.PreviousFiles, isUpdate ? localMod?.FilePath : null);
            await LoadModsAsync(false, default);
            if (downloads.HasValue)
                _allRemoteMods.FirstOrDefault(m => m.RemoteInfo?.SHA256 == remoteInfo.SHA256)?.SetDownloadCount(downloads.Value);
            RefreshList();
            return;
        }
        var targetPath = gameRunning
            ? System.IO.Path.Combine(_stagingService.GetStagingPath(gamePath),
                isUpdate && localMod != null ? localMod.FileName : fileName)
            : System.IO.Path.Combine(gamePath, "Mods", fileName);

        if (isUpdate && localMod != null && !string.IsNullOrEmpty(localMod.FilePath) && !gameRunning)
            targetPath = localMod.FilePath;
        var count = await DownloadFileAsync(client, downloadUrl, targetPath);
        if (gameRunning) _stagingService.Refresh(gamePath);

        foreach (var card in _allRemoteMods.Where(m => string.Equals(m.FileName, fileName, StringComparison.OrdinalIgnoreCase)))
        {
            if (card.RemoteInfo?.SHA256 != remoteInfo.SHA256)
            {
                card.RemoteInfo = remoteInfo;
                card.Version = remoteInfo.Version;
            }
            if (count.HasValue) card.SetDownloadCount(count.Value);
            card.LocalInstalledVersion = remoteInfo.Version;
            card.IsStaged = gameRunning;
            card.IsLocallyInstalled = true;
        }
        if (!isUpdate)
        {
            _allLocalMods.RemoveAll(m => string.Equals(m.FilePath, targetPath, StringComparison.OrdinalIgnoreCase));
            _allLocalMods.Add(new LocalMod { Name = remoteInfo.Name, FilePath = targetPath,
                Version = remoteInfo.Version, RemoteInfo = remoteInfo, IsStaged = gameRunning });
        }
    }

    private static async Task<long?> DownloadFileAsync(HttpClient client, string downloadUrl, string targetPath)
    {
        return await ModDelivery.InstallAsync(client, downloadUrl, targetPath);
    }

    private static ModInfo ResolveModDependency(string dependency, IReadOnlyList<ModInfo> remoteMods)
    {
        var dependencyFileName = EnsureDllFileName(ResolveDependencyFileName(dependency, "Mods"));
        var dependencyName = System.IO.Path.GetFileNameWithoutExtension(dependencyFileName);

        var match = remoteMods.FirstOrDefault(r =>
            r.Name.Equals(dependency, StringComparison.OrdinalIgnoreCase) ||
            r.Name.Equals(dependencyName, StringComparison.OrdinalIgnoreCase) ||
            System.IO.Path.GetFileName(r.FileName).Equals(dependencyFileName, StringComparison.OrdinalIgnoreCase) ||
            System.IO.Path.GetFileNameWithoutExtension(r.FileName).Equals(dependencyName, StringComparison.OrdinalIgnoreCase));

        return match ?? new ModInfo
        {
            Name = dependencyName,
            FileName = dependencyFileName,
            GameVersion = "*",
            Source = ModInfo.MirrorSource
        };
    }

    private bool IsModDependencySatisfied(ModInfo dependencyInfo, string fileName)
    {
        var localMod = _allLocalMods.OrderByDescending(m => m.IsStaged).FirstOrDefault(m =>
            !m.IsPendingDelete &&
            !m.IsDisabled &&
            System.IO.Path.GetFileName(m.FilePath).Equals(fileName, StringComparison.OrdinalIgnoreCase));

        if (localMod == null) return false;
        if (string.IsNullOrWhiteSpace(dependencyInfo.Version)) return true;

        var localVersion = localMod.Version.Replace(" (暂存)", "", StringComparison.OrdinalIgnoreCase).Trim();
        return localVersion.Equals(dependencyInfo.Version, StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveDownloadFileName(ModInfo remoteInfo, string defaultFolder)
    {
        var value = !string.IsNullOrWhiteSpace(remoteInfo.FileName)
            ? remoteInfo.FileName
            : remoteInfo.DownloadLink;

        if (string.IsNullOrWhiteSpace(value) && defaultFolder == "Mods" && !string.IsNullOrWhiteSpace(remoteInfo.Name))
        {
            value = remoteInfo.Name + ".dll";
        }

        var fileName = ResolveDependencyFileName(value, defaultFolder);
        return defaultFolder == "Mods" ? EnsureDllFileName(fileName) : fileName;
    }

    private static string ResolveDependencyFileName(string? dependency, string defaultFolder)
    {
        if (string.IsNullOrWhiteSpace(dependency)) return string.Empty;

        var value = dependency.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            value = uri.LocalPath;
        }

        value = value.Replace('\\', '/');
        var fileName = System.IO.Path.GetFileName(value);
        return string.IsNullOrWhiteSpace(fileName) && defaultFolder == "Mods"
            ? EnsureDllFileName(value)
            : fileName;
    }

    private static string EnsureDllFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return string.Empty;
        return string.IsNullOrWhiteSpace(System.IO.Path.GetExtension(fileName))
            ? fileName + ".dll"
            : fileName;
    }

    private static string BuildDownloadUrl(ModInfo remoteInfo, string fileName, string defaultFolder)
    {
        if (!string.IsNullOrWhiteSpace(remoteInfo.DownloadLink))
        {
            return ResolveDownloadReference(remoteInfo.DownloadLink, defaultFolder, remoteInfo.Source);
        }

        return remoteInfo.Source == ModInfo.MirrorSource
            ? ModDelivery.Reference($"{defaultFolder}/{fileName}", remoteInfo.SHA256)
            : BuildGiteeDownloadUrl($"{defaultFolder}/{fileName}");
    }

    private static string ResolveDownloadReference(string reference, string defaultFolder, string source)
    {
        var trimmed = reference.Trim();
        if (source != ModInfo.MirrorSource && Uri.TryCreate(trimmed, UriKind.Absolute, out _))
        {
            return trimmed;
        }

        var relativePath = trimmed.Replace('\\', '/').TrimStart('/');
        if (!relativePath.Contains('/'))
        {
            relativePath = $"{defaultFolder}/{relativePath}";
        }

        return source == ModInfo.MirrorSource
            ? ModDelivery.Reference(relativePath)
            : BuildGiteeDownloadUrl(relativePath);
    }

    private static string BuildGiteeDownloadUrl(string relativePath)
    {
        return $"https://gitee.com/lxymahatma/ModLinks/raw/dev/{EscapeRelativePath(relativePath)}";
    }

    private static string EscapeRelativePath(string relativePath)
    {
        return string.Join("/",
            relativePath.Replace('\\', '/')
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(Uri.EscapeDataString));
    }

    private void ShowDownloadSuccess(bool isUpdate, bool gameRunning, int modDependencyCount, int libDependencyCount)
    {
        var dependencyCount = modDependencyCount + libDependencyCount;
        if (gameRunning)
        {
            if (dependencyCount == 0)
            {
                _notificationService.ShowSuccess(I18nService.Instance["Mods_Pending"]);
                return;
            }

            var parts = new List<string>();
            if (modDependencyCount > 0) parts.Add(string.Format(I18nService.Instance["Mods_Staged"], modDependencyCount + 1));
            else parts.Add(I18nService.Instance["Mods_Stage"]);
            if (libDependencyCount > 0) parts.Add(string.Format(I18nService.Instance["Mods_Libs"], libDependencyCount));

            _notificationService.ShowSuccess(string.Join(" · ", parts) + I18nService.Instance["Mods_Restart"]);
            return;
        }

        var actionText = isUpdate ? I18nService.Instance["Mods_Updated"] : I18nService.Instance["Mods_Downloaded"];
        _notificationService.ShowSuccess(dependencyCount > 0
            ? string.Format(I18nService.Instance["Mods_Dependencies"], actionText, dependencyCount)
            : actionText);
    }


}
