using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.DependencyInjection;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using MdModManager.Services;
using MdModManager.Models;

namespace MdModManager.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    public SocialViewModel Social { get; } = new();
    public ModManagerViewModel? ModManager { get; }
    private readonly IConfigService? _configService;
    private readonly IGamePathService? _gamePathService;
    private readonly INotificationService? _notificationService;
    private readonly ModStagingService? _stagingService;
    private readonly INavigationService? _navigationService;
    private readonly IAnnouncementService? _announcementService;
    private readonly IModUpdateService? _modUpdateService;
    private readonly BetterMdConflictService? _betterMdConflictService;
    private static readonly string[] LaunchCleanupModNames =
    [
        "Multiplayer",
        "MuseDashEnsemble"
    ];
    private bool _isInitialized;
    private bool _pendingSponsor;
    private SharedResource? _pendingResource;
    private bool _hasCheckedBetterMdConflicts;
    private string? _checkedLoaderPath;
    private MdenGlobalSearchRequest? _pendingGlobalSearchRequest;
    private MdenGlobalSearchRequest? _queuedGlobalSearchRequest;
    private bool _isHandlingGlobalSearchRequest;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsManagement), nameof(ManagementPage), nameof(SettingsPage), nameof(AccountPage), nameof(ShowAccountMenu))]
    [NotifyPropertyChangedFor(nameof(IsHomeSection), nameof(IsLocalSection), nameof(ShowLocalMenu), nameof(IsCommunitySection),
        nameof(IsAccountSection), nameof(IsSettingsSection), nameof(IsAlbumSection), nameof(IsSearchSection))]
    private object? _currentPage;

    public bool IsAlbumSection => IsAlbumCollectionSectionPage(CurrentPage);
    public bool IsSearchSection => CurrentPage is GlobalChartSearchViewModel || IsAlbumSection;
    public bool IsCommunitySection => CurrentPage is ChartDownloadViewModel or TimingZoneViewModel
        or GlobalChartSearchViewModel or DownloadManagerViewModel or OnlineLobbyViewModel or ReplayHubViewModel
        or UploadPaneViewModel or ModManagerViewModel { IsDownloadPage: true } || IsAlbumSection;
    public bool IsAccountSection => CurrentPage is AccountViewModel or SponsorViewModel;
    public bool IsSettingsSection => CurrentPage is SettingsViewModel or TutorialViewModel;
    public bool IsHomeSection => CurrentPage is WelcomeViewModel;
    public SettingsViewModel? SettingsPage => CurrentPage as SettingsViewModel;
    public AccountViewModel? AccountPage => CurrentPage as AccountViewModel;
    public bool ShowAccountMenu => AccountPage != null;
    public bool ShowLocalMenu => !IsManagement && !IsHomeSection && !IsCommunitySection && !IsSettingsSection && !ShowAccountMenu;
    public bool IsLocalSection => ShowLocalMenu && !IsAccountSection;

    private CancellationTokenSource? _currentPageCts;

    [ObservableProperty]
    private string _gamePathStatus = "Checking...";

    /// <summary>绑定到左下角通知气泡列表</summary>
    public ObservableCollection<DownloadNotification> Notifications =>
        _notificationService?.Notifications ?? new ObservableCollection<DownloadNotification>();

    public string CustomBackgroundImagePath => _configService?.Config?.CustomBackgroundImagePath ?? string.Empty;
    public double CustomBackgroundOpacity => _configService?.Config?.CustomBackgroundOpacity ?? 0.2;
    
    /// <summary>1.0 减去亮度所得的黑暗度遮罩透明度</summary>
    [ObservableProperty]
    private double _customBackgroundDarkness = 0.8;

    /// <summary>当暂存目录有未安装 Mod 文件时为 true，用于侧栏显示 !!!</summary>
    public bool HasStagedMods => _stagingService?.HasPendingFiles ?? false;

    [ObservableProperty]
    private Avalonia.Media.Imaging.Bitmap? _customBackgroundBitmap;

    [ObservableProperty]
    private bool _isNormalTheme = true;

    [ObservableProperty]
    private Avalonia.Media.IBrush _sidebarBackground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#191820"));

    [ObservableProperty]
    private Avalonia.Media.IBrush _floatingPanelBackground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#1A1A1A"));

    [ObservableProperty]
    private Avalonia.Media.IBrush _floatingPanelBorder = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#333333"));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarWidth))]
    private bool _isSidebarExpanded = true;

    public double SidebarWidth => IsSidebarExpanded ? 196 : 72;

    [ObservableProperty]
    private Avalonia.Media.IBrush _contentBackground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#131219"));

    [ObservableProperty]
    private Avalonia.Media.IBrush _windowBackground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#131219"));


    [ObservableProperty]
    private Avalonia.Media.IBrush _themeTextMainBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#E0E0E0"));

    [ObservableProperty]
    private Avalonia.Media.IBrush _themeTextSubBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#A0A0A0"));

    [ObservableProperty]
    private Avalonia.Media.IBrush _themeTextTertiaryBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#606060"));

    [ObservableProperty]
    private Avalonia.Media.IBrush _navButtonMainBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#E0E0E0"));

    [ObservableProperty]
    private Avalonia.Media.IBrush _navButtonSubBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#A0A0A0"));

    /// <summary>整个窗口的透明度（0.1~1.0）</summary>
    [ObservableProperty]
    private double _windowOpacityValue = 1.0;

    /// <summary>当前字体族</summary>
    [ObservableProperty]
    private Avalonia.Media.FontFamily _currentFontFamily = Avalonia.Media.FontFamily.Default;

    // 内容区以 14 为设计基准，固定为收起侧栏可显示三列的字号。
    public double CurrentFontSize => 15.0;
    public double FontScale => CurrentFontSize / 14.0;

    [ObservableProperty]
    private double _backgroundBlurRadius = 0.0;

    /// <summary>使用说明按钮是否显示红点提示</summary>
    [ObservableProperty]
    private bool _showTutorialBadge;

    public MainWindowViewModel()
    {
        // 供设计器使用
    }

    public MainWindowViewModel(
        IConfigService configService,
        IGamePathService gamePathService,
        INotificationService notificationService,
        ModStagingService stagingService,
        INavigationService navigationService,
        IAnnouncementService announcementService,
        IModUpdateService modUpdateService,
        BetterMdConflictService betterMdConflictService)
    {
        _configService = configService;
        _gamePathService = gamePathService;
        _notificationService = notificationService;
        _stagingService = stagingService;
        _navigationService = navigationService;
        _announcementService = announcementService;
        _modUpdateService = modUpdateService;
        ModManager = Ioc.Default.GetRequiredService<ModManagerViewModel>();
        _betterMdConflictService = betterMdConflictService;

        UpdateFontFamily();

        UpdateThemeColors();

        // 首帧直接提供欢迎页，不能依赖窗口 Opened 后的异步初始化。
        CurrentPage = Ioc.Default.GetRequiredService<WelcomeViewModel>();
        RuntimeLog.Write("MainWindowViewModel", "首屏已设置为 WelcomeViewModel。");

        // 当 HasPendingFiles 变化时，通知 UI 更新 HasStagedMods
        _stagingService.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ModStagingService.HasPendingFiles))
                OnPropertyChanged(nameof(HasStagedMods));
        };

        // 订阅语言变更以重新触发游戏路径通知（更新语言）
        Services.I18nService.Instance.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == "Item")
            {
                CheckAndShowNotification();
            }
        };

        if (_navigationService != null)
        {
            _navigationService.OnRequestConfigNavigation += async (filePath) =>
            {
                await NavigateToConfigWithFileAsync(filePath);
            };
            _navigationService.OnRequestModDownloadNavigation += async (modName) =>
            {
                await NavigateToModDownloadWithFocusAsync(modName);
            };
            _navigationService.OnRequestGlobalChartSearchNavigation += async (request) =>
            {
                if (!_isInitialized)
                {
                    _pendingGlobalSearchRequest = request;
                    return;
                }

                await NavigateToGlobalChartSearchWithRequestAsync(request);
            };

        }
    }

    private async Task NavigateToConfigWithFileAsync(string filePath)
    {
        CleanupCurrentPage();

        var vm = Ioc.Default.GetRequiredService<ConfigManagerViewModel>();
        vm.PreSelectedFilePath = filePath;
        CurrentPage = vm;
        await vm.InitializeAsync(_currentPageCts!.Token);
    }

    private Task NavigateToModDownloadWithFocusAsync(string modName) =>
        OpenModsAsync(download: true, modName);

    [RelayCommand]
    private Task NavigateToModDownloadAsync() => OpenModsAsync(download: true);

    private async Task OpenModsAsync(bool download, string? modName = null, string? sharedId = null)
    {
        CleanupCurrentPage();
        var token = _currentPageCts!.Token;
        var vm = ModManager!;
        var switchingMode = ReferenceEquals(CurrentPage, vm) && vm.IsDownloadPage != download;
        vm.IsDownloadPage = download;
        CurrentPage = vm;
        if (switchingMode)
        {
            OnPropertyChanged(nameof(IsCommunitySection));
            OnPropertyChanged(nameof(IsLocalSection));
            OnPropertyChanged(nameof(ShowLocalMenu));
        }
        await vm.InitializeAsync(forceRefresh: download || modName != null, token);
        if (!token.IsCancellationRequested && modName != null)
            vm.FocusDownloadMod(modName);
        if (!token.IsCancellationRequested && sharedId != null && !vm.FocusSharedMod(sharedId))
            _notificationService?.ShowInfo(I18nService.Instance["Share_Unavailable"]);
    }

    private async Task NavigateToGlobalChartSearchWithRequestAsync(MdenGlobalSearchRequest request)
    {
        // 连续外部跳转只保留最新请求，避免释放仍在搜索的页面。
        _queuedGlobalSearchRequest = request;
        if (_isHandlingGlobalSearchRequest)
            return;

        _isHandlingGlobalSearchRequest = true;
        try
        {
            while (_queuedGlobalSearchRequest is { } nextRequest)
            {
                _queuedGlobalSearchRequest = null;
                var vm = Ioc.Default.GetRequiredService<GlobalChartSearchViewModel>();
                if (!ReferenceEquals(CurrentPage, vm))
                {
                    CleanupCurrentPage();
                    CurrentPage = vm;
                    await vm.InitializeAsync(_currentPageCts!.Token);
                }

                await vm.OpenMdenSearchAsync(nextRequest);
            }
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("MainWindowViewModel", $"缺谱搜索跳转失败：{ex}");
            _notificationService?.ShowFailure(I18nService.Instance["Main_Missing"], ex.Message);
        }
        finally
        {
            _isHandlingGlobalSearchRequest = false;
        }
    }

    public async Task InitializeAsync()
    {
        if (_configService == null || _gamePathService == null) return;

        // 从配置中恢复侧栏状态
        IsSidebarExpanded = _configService.Config.IsSidebarExpanded;

        // 构造阶段已设置欢迎页；保留空页面兜底，避免初始化重入时出现内容区为空。
        CurrentPage ??= Ioc.Default.GetRequiredService<WelcomeViewModel>();

        var configuredGamePath = _configService.Config.GamePath;
        var resolvedGamePath = await Task.Run(() =>
        {
            if (_gamePathService.IsValidGamePath(configuredGamePath))
                return configuredGamePath;

            return _gamePathService.DetectGamePath();
        });

        var hasValidGamePath = !string.IsNullOrWhiteSpace(resolvedGamePath);
        if (hasValidGamePath && !string.Equals(configuredGamePath, resolvedGamePath, System.StringComparison.OrdinalIgnoreCase))
        {
            _configService.Config.GamePath = resolvedGamePath!;
            await _configService.SaveAsync();
        }

        if (hasValidGamePath) RuntimeLog.RemoveLegacyGameLog(resolvedGamePath!);
        UpdateGamePathStatus(hasValidGamePath);
        CheckAndShowNotification(hasValidGamePath);
        UpdateBackground();
        UpdateTransparency();
        // 从配置中初始化特效值
        BackgroundBlurRadius = _configService.Config.BackgroundBlurRadius;

        await Views.NoticePanel.TipsAsync(_configService, Views.NoticePanel.Guide.Welcome);

        if (hasValidGamePath)
        {
            if (!string.Equals(_checkedLoaderPath, resolvedGamePath, StringComparison.OrdinalIgnoreCase))
            {
                _checkedLoaderPath = resolvedGamePath;
                try
                {
                    await Ioc.Default.GetRequiredService<SettingsViewModel>()
                        .InstallCustomChartsFromGuideAsync(startup: true);
                }
                catch (Exception ex)
                {
                    RuntimeLog.Write("CustomChartEnvironment", ex.ToString());
                }
            }
            try
            {
                var migration = await Task.Run(() => LegacyLibraryMigrationService.Migrate(_configService!.Config.GamePath));
                if (migration.Errors.Count > 0)
                {
                    RuntimeLog.Write("LibraryMigration", string.Join("\n", migration.Errors));
                    _notificationService?.ShowFailure(I18nService.Instance["Main_Partial"], I18nService.Instance["Main_Permission"]);
                }
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("LibraryMigration", ex.ToString());
                _notificationService?.ShowFailure(I18nService.Instance["Main_Failed"], I18nService.Instance["Main_Kept"] + ex.Message);
            }
        }

        // 异步尝试获取公告，但不阻塞主进程
        var announcements = TryShowAnnouncementAsync();

        // 初始化红点提示（当前版本新内容标记）
        InitializeBadges();
        var startupMods = CurrentPage is not ModManagerViewModel ? ModManager?.RefreshUpdateBadgeAsync() : null;

        UpdateBackgroundBlurRadius();
        UpdateThemeColors();

        _currentPageCts?.Cancel();
        _currentPageCts = new CancellationTokenSource();

        if (CurrentPage is MelonLoaderViewModel mlvm)
            await mlvm.InitializeAsync(_currentPageCts.Token);
        else if (CurrentPage is ModManagerViewModel mmvm)
            await mmvm.InitializeAsync(_currentPageCts.Token);
        else if (CurrentPage is ConfigManagerViewModel cmvm)
            await cmvm.InitializeAsync(_currentPageCts.Token);
        else if (CurrentPage is ChartManagerViewModel chvm)
            await chvm.InitializeAsync(_currentPageCts.Token);
        else if (CurrentPage is ReplayManagerViewModel rpvm)
            await rpvm.InitializeAsync(_currentPageCts.Token);
        else if (CurrentPage is GlobalChartSearchViewModel gsvm)
            await gsvm.InitializeAsync(_currentPageCts.Token);
        else if (CurrentPage is OnlineLobbyViewModel olvm)
            await olvm.InitializeAsync(_currentPageCts.Token);
        else if (CurrentPage is WelcomeViewModel wvm)
            await wvm.InitializeAsync();
        else if (CurrentPage is SponsorViewModel spvm)
            await spvm.InitializeAsync();
        else if (CurrentPage is TutorialViewModel tvm)
        {
            // 使用说明无需异步初始化
        }

        // 后台预加载谱面列表 (三种分类的第一页)
        _ = Ioc.Default.GetRequiredService<ChartDownloadViewModel>().PreloadAllSortsAsync();

        if (hasValidGamePath && ModManager != null)
            _ = CheckBetterMdConflictsAsync(resolvedGamePath!, startupMods, announcements);
        _isInitialized = true;
        var pendingGlobalSearch = _pendingGlobalSearchRequest ?? _navigationService?.ConsumePendingGlobalChartSearch();
        _pendingGlobalSearchRequest = null;
        if (_pendingResource is { } shared)
        {
            _pendingResource = null;
            OpenResource(shared);
        }
        else if (_pendingSponsor)
        {
            _pendingSponsor = false;
            OpenSponsorFromLink();
        }
        else if (pendingGlobalSearch != null)
        {
            await NavigateToGlobalChartSearchWithRequestAsync(pendingGlobalSearch);
        }
    }

    private async Task CheckBetterMdConflictsAsync(string gamePath, Task<IReadOnlyList<LocalMod>>? scan, Task announcements)
    {
        if (_hasCheckedBetterMdConflicts || _configService == null || ModManager == null || _betterMdConflictService == null)
            return;

        _hasCheckedBetterMdConflicts = true;
        try
        {
            await announcements;
            var mods = scan == null ? ModManager.LocalMods : await scan;
            if (gamePath != _configService.Config.GamePath) return;
            await PromptDeprecatedModsAsync(gamePath, _betterMdConflictService.FindConflicts(mods));
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("BetterMdConflicts", ex.GetType().Name);
        }
    }

    private async Task PromptDeprecatedModsAsync(string gamePath, IReadOnlyList<BetterMdConflict> conflicts)
    {
        if (conflicts.Count == 0 || Avalonia.Application.Current?.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop ||
            desktop.MainWindow is not Avalonia.Controls.Window { IsVisible: true } mainWindow)
        {
            return;
        }

        if (!await MdModManager.Views.BetterMdConflictDialog.ShowDialogAsync(mainWindow, conflicts)
            || gamePath != _configService?.Config.GamePath)
            return;

        var result = await _betterMdConflictService!.DisableAsync(conflicts);
        if (result.DisabledCount > 0)
        {
            _notificationService?.ShowSuccess(string.Format(I18nService.Instance["BetterMdConflict_Disabled"], result.DisabledCount));
        }

        if (result.FailedMods.Count > 0)
        {
            _notificationService?.ShowFailure(I18nService.Instance["BetterMdConflict_DisableFailed"], string.Join(", ", result.FailedMods));
        }
    }

    private void UpdateGamePathStatus(bool? isValidGamePath = null)
    {
        if (_configService != null && _gamePathService != null)
        {
            GamePathStatus = (isValidGamePath ?? _gamePathService.IsValidGamePath(_configService.Config.GamePath))
                ? $"Game Path: {_configService.Config.GamePath}"
                : "Game Path: Not Set or Invalid";
        }
    }

    public void UpdateBackgroundBrightness()
    {
        OnPropertyChanged(nameof(CustomBackgroundOpacity));
        CustomBackgroundDarkness = 1.0 - CustomBackgroundOpacity;
    }

    public void UpdateBackground()
    {
        var path = CustomBackgroundImagePath;
        Avalonia.Media.Imaging.Bitmap? bitmap = null;
        if (System.IO.File.Exists(path))
        {
            try
            {
                using var stream = System.IO.File.OpenRead(path);
                bitmap = new Avalonia.Media.Imaging.Bitmap(stream);
            }
            catch (System.Exception ex)
            {
                System.Console.WriteLine($"无法加载背景图: {ex.Message}");
            }
        }

        var previous = CustomBackgroundBitmap;
        CustomBackgroundBitmap = bitmap;
        previous?.Dispose();
        UpdateBackgroundBrightness();
        UpdateWindowOpacity();
        UpdateThemeColors();
    }

    public void UpdateThemeColors()
    {
        var usesBackdrop = _configService?.Config.WindowTransparencyMode is "Transparent" or "Mica" or "AcrylicBlur";
        IsNormalTheme = CustomBackgroundBitmap == null && !usesBackdrop;
        WindowBackground = usesBackdrop ? Avalonia.Media.Brushes.Transparent
            : Avalonia.Media.SolidColorBrush.Parse("#131219");
        // 读取当前主题偏好

        // 处理自定义全局文本颜色
        var customColorHex = _configService?.Config?.CustomThemeTextColor;
        Avalonia.Media.Color parsedColor = default;
        bool hasCustomColor = !string.IsNullOrEmpty(customColorHex) && Avalonia.Media.Color.TryParse(customColorHex, out parsedColor);
        Avalonia.Media.SolidColorBrush? customBrush = hasCustomColor ? new Avalonia.Media.SolidColorBrush(parsedColor) : null;
        Avalonia.Media.Color subColor = hasCustomColor ? Avalonia.Media.Color.FromArgb(190, parsedColor.R, parsedColor.G, parsedColor.B) : default;
        Avalonia.Media.SolidColorBrush? customSubBrush = hasCustomColor ? new Avalonia.Media.SolidColorBrush(subColor) : null;

        var accent = Avalonia.Media.Color.TryParse(_configService?.Config.CustomThemeColor ?? "", out var configured)
            ? configured : Avalonia.Media.Color.Parse("#FF76A9");
        Avalonia.Media.Color Shade(byte alpha) => Avalonia.Media.Color.FromArgb(alpha, accent.R, accent.G, accent.B);
        Avalonia.Media.SolidColorBrush Tint(byte alpha) => new(Shade(alpha));
        var accentBrush = new Avalonia.Media.SolidColorBrush(accent);
        var accentHoverBrush = Tint(230);
        var accentPressedBrush = Tint(200);

        // --- 处理右侧面板文本颜色 ---
        var rightColorHex = _configService?.Config?.RightPanelTextColor;
        Avalonia.Media.Color rightParsedColor = default;
        bool hasRightColor = !string.IsNullOrEmpty(rightColorHex) && Avalonia.Media.Color.TryParse(rightColorHex, out rightParsedColor);
        
        Avalonia.Media.SolidColorBrush? rightMainBrush = null;
        Avalonia.Media.SolidColorBrush? rightSubBrush = null;
        Avalonia.Media.SolidColorBrush? rightTertiaryBrush = null;
        
        if (hasRightColor)
        {
            rightMainBrush = new Avalonia.Media.SolidColorBrush(rightParsedColor);
            rightSubBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(190, rightParsedColor.R, rightParsedColor.G, rightParsedColor.B));
            rightTertiaryBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(175, rightParsedColor.R, rightParsedColor.G, rightParsedColor.B));
        }

        if (IsNormalTheme)
        {
            SidebarBackground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#191820"));
            ContentBackground = WindowBackground;
            ThemeTextMainBrush = rightMainBrush ?? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#F7F4FA"));
            ThemeTextSubBrush = rightSubBrush ?? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#C5BFCE"));
            ThemeTextTertiaryBrush = rightTertiaryBrush ?? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#A39BAF"));
            FloatingPanelBackground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#211F2A"));
            FloatingPanelBorder = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#3D2131"));
        }
        else
        {
            SidebarBackground = Avalonia.Media.Brushes.Transparent;
            ContentBackground = Avalonia.Media.Brushes.Transparent;

            ThemeTextMainBrush = rightMainBrush ?? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#F7F4FA"));
            ThemeTextSubBrush = rightSubBrush ?? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#C5BFCE"));
            ThemeTextTertiaryBrush = rightTertiaryBrush ?? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#A39BAF"));
            FloatingPanelBackground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#99241820"));
            FloatingPanelBorder = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#3D2131"));
        }

        NavButtonMainBrush = customBrush ?? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#F7F4FA"));
        NavButtonSubBrush = customSubBrush ?? new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#C5BFCE"));

        Avalonia.Media.IBrush cardBg, modCardBg, controlBg, controlHoverBg, controlPressedBg;
        bool showTransparentCards = !IsNormalTheme;
        if (!showTransparentCards)
        {
            cardBg = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#211F2A"));
            modCardBg    = cardBg;
            controlBg    = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#1D1B25"));
            controlHoverBg   = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#2B2836"));
            controlPressedBg = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#393343"));
        }
        else
        {
            cardBg           = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#802D1E28"));
            modCardBg        = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#80231820"));
            controlBg        = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#8020161D"));
            controlHoverBg   = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#992C1E28"));
            controlPressedBg = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#B33B2835"));
        }

        if (Avalonia.Application.Current is { } app)
        {
            var colors = app.Resources;
            colors["SettingsCardBgBrush"] = IsNormalTheme
                ? cardBg : Avalonia.Media.SolidColorBrush.Parse("#802D232C");
            colors["DialogBgBrush"] = Avalonia.Media.SolidColorBrush.Parse("#211F2A");

            colors["ThemeTextMainBrush"] = ThemeTextMainBrush;
            colors["ThemeTextSubBrush"]  = ThemeTextSubBrush;
            colors["ThemeTextTertiaryBrush"] = ThemeTextTertiaryBrush;
            colors["NavButtonMainBrush"] = NavButtonMainBrush;
            colors["NavButtonSubBrush"]  = NavButtonSubBrush;
            colors["CardBgBrush"]        = cardBg;
            colors["CardTextMainBrush"] = ThemeTextMainBrush;
            colors["CardTextSubBrush"] = ThemeTextSubBrush;
            colors["ModCardBgBrush"]     = modCardBg;
            colors["ControlBgBrush"]     = controlBg;
            colors["ControlHoverBgBrush"]    = controlHoverBg;
            colors["ControlPressedBgBrush"] = controlPressedBg;

            colors["WelcomeStatusBgBrush"] = cardBg;
            colors["ShellSidebarBrush"] = SidebarBackground;
            colors["ShellContentBrush"] = ContentBackground;
            colors["ShellOutlineBrush"] = Avalonia.Media.SolidColorBrush.Parse("#373441");
            colors["ShellDividerBrush"] = Avalonia.Media.SolidColorBrush.Parse("#302D39");
            colors["ControlBorderBrush"] = Avalonia.Media.SolidColorBrush.Parse("#45404F");
            colors["AccentSoftBrush"] = Tint(35);
            colors["NavHoverBrush"] = Tint(20);
            colors["NavPressedBrush"] = Tint(42);
            colors["SoftSuccessBrush"] = Avalonia.Media.SolidColorBrush.Parse("#72DEC0");
            colors["SoftDangerBrush"] = Avalonia.Media.SolidColorBrush.Parse("#FF8B9E");
            colors["AccentBorderBrush"] = Tint(82);
            colors["AccentWashBrush"] = new Avalonia.Media.LinearGradientBrush
            {
                StartPoint = new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
                EndPoint = new Avalonia.RelativePoint(1, 0.7, Avalonia.RelativeUnit.Relative),
                GradientStops =
                {
                    new Avalonia.Media.GradientStop(Shade(41), 0),
                    new Avalonia.Media.GradientStop(Shade(8), 1)
                }
            };

            // 控件和图标共用同一组主题色
            colors["ThemeAccentBrush"] = colors["SvgIconBrush"] = accentBrush;
            colors["ThemeAccentBrushPointerOver"] = colors["SvgIconHoverBrush"] = accentHoverBrush;
            colors["ThemeAccentBrushPressed"] = colors["SvgIconPressedBrush"] = accentPressedBrush;

            // 根据主题色亮度自动计算对比色（黑或白），用于按钮文字
            var luminance = 0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B;
            var contrastColor = luminance > 150
                ? Avalonia.Media.Color.Parse("#190F18")
                : Avalonia.Media.Color.Parse("#FFFFFF");
            colors["SvgIconContrastBrush"] = new Avalonia.Media.SolidColorBrush(contrastColor);

            // 让滑动条滑块也跟随主题色
            colors["ScrollBarThumbFill"] = Tint(145);
            colors["ScrollBarThumbFillPointerOver"] = accentHoverBrush;
            colors["ScrollBarThumbFillPressed"] = accentPressedBrush;

            // 让下拉菜单选中/悬停高亮色也跟随主题色
            colors["ComboBoxItemBackgroundPointerOver"] = Tint(30);
            colors["ComboBoxItemBackgroundSelected"] = Tint(48);
            colors["ComboBoxItemBackgroundSelectedPointerOver"] = Tint(62);

            // 让下拉菜单项的文本颜色跟随“右侧面板文本颜色”
            colors["ComboBoxItemForeground"] = ThemeTextMainBrush;
            colors["ComboBoxItemForegroundPointerOver"] = ThemeTextMainBrush;
            colors["ComboBoxItemForegroundSelected"] = ThemeTextMainBrush;
            colors["ComboBoxItemForegroundSelectedPointerOver"] = ThemeTextMainBrush;

            // 让拉条 (Slider) 也跟随主题色
            colors["SliderTrackValueFill"] = accentBrush;
            colors["SliderTrackValueFillPointerOver"] = accentHoverBrush;
            colors["SliderTrackValueFillPressed"] = accentPressedBrush;
            colors["SliderThumbBackground"] = accentBrush;
            colors["SliderThumbBackgroundPointerOver"] = accentHoverBrush;
            colors["SliderThumbBackgroundPressed"] = accentPressedBrush;

            // 让勾选框 (CheckBox) 也跟随主题色
            colors["CheckBoxCheckBackgroundFillChecked"] = accentBrush;
            colors["CheckBoxCheckBackgroundFillCheckedPointerOver"] = accentHoverBrush;
            colors["CheckBoxCheckBackgroundFillCheckedPressed"] = accentPressedBrush;
            colors["CheckBoxCheckBackgroundStrokeChecked"] = accentBrush;
            colors["CheckBoxCheckBackgroundStrokeCheckedPointerOver"] = accentHoverBrush;
            colors["CheckBoxCheckBackgroundStrokeCheckedPressed"] = accentPressedBrush;
            colors["CheckBoxCheckBackgroundFillIndeterminate"] = accentBrush;
            colors["CheckBoxCheckBackgroundFillIndeterminatePointerOver"] = accentHoverBrush;
            colors["CheckBoxCheckBackgroundFillIndeterminatePressed"] = accentPressedBrush;

            app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            var fluent = app.Styles.OfType<Avalonia.Themes.Fluent.FluentTheme>().FirstOrDefault();
            if (fluent != null && fluent.Palettes.TryGetValue(Avalonia.Styling.ThemeVariant.Dark, out var palette))
                palette.Accent = accent;
        }
    }

    /// <summary>根据配置更新窗口透明效果</summary>
    public void UpdateTransparency()
    {
        var desktop = Avalonia.Application.Current?.ApplicationLifetime
            as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;
        if (desktop?.MainWindow == null) return;

        var mode = _configService?.Config?.WindowTransparencyMode ?? "None";
        desktop.MainWindow.TransparencyLevelHint = mode switch
        {
            "Mica"            => new[]
            {
                Avalonia.Controls.WindowTransparencyLevel.Mica,
                Avalonia.Controls.WindowTransparencyLevel.AcrylicBlur,
                Avalonia.Controls.WindowTransparencyLevel.Transparent
            },
            "AcrylicBlur"     => new[]
            {
                Avalonia.Controls.WindowTransparencyLevel.AcrylicBlur,
                Avalonia.Controls.WindowTransparencyLevel.Transparent
            },
            // 无特效时由圆角外框绘制不透明底色，保留四角的透明像素。
            _ => new[] { Avalonia.Controls.WindowTransparencyLevel.Transparent }
        };

        UpdateThemeColors();
        UpdateWindowOpacity();
    }

    /// <summary>更新图片不透明度 — 当有背景图时，滑动条控制图片的 Opacity；否则保持 1.0</summary>
    public void UpdateWindowOpacity()
    {
        if (CustomBackgroundBitmap != null)
        {
            WindowOpacityValue = _configService?.Config?.WindowOpacity ?? 1.0;
        }
        else
        {
            WindowOpacityValue = 1.0;
        }
    }

    /// <summary>更新全局字体</summary>
    public void UpdateFontFamily()
    {
        CurrentFontFamily = AppFonts.Resolve(_configService?.Config.CustomFontFamily);
    }

    public void UpdateBackgroundBlurRadius()
    {
        BackgroundBlurRadius = _configService?.Config?.BackgroundBlurRadius ?? 0.0;
    }

    private void CheckAndShowNotification(bool? isValidGamePath = null)
    {
        if (_notificationService == null || _configService == null || _gamePathService == null) return;
        
        _notificationService.ClearPersistentNotifications();

        var gamePath = _configService.Config.GamePath;
        if (string.IsNullOrEmpty(gamePath) || !(isValidGamePath ?? _gamePathService.IsValidGamePath(gamePath)))
        {
            _notificationService.ShowInfo(I18nService.Instance["Main_Manual"], -1);
        }
        else
        {
            try
            {
                var steamNameRaw = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("LastGameNameUsed") as string;
                if (!string.IsNullOrEmpty(steamNameRaw))
                {
                    var bytes = System.Text.Encoding.GetEncoding(0).GetBytes(steamNameRaw);
                    var steamNameStr = System.Text.Encoding.UTF8.GetString(bytes);

                    _notificationService.ShowInfo(I18nService.Instance["Main_Welcome"] + "\n" + steamNameStr, 1500);
                }
                else
                {
                    _notificationService.ShowInfo(I18nService.Instance["Main_Welcome"], 1500);
                }
            }
            catch
            {
                // 如果注册表访问失败，回退到默认
                _notificationService.ShowInfo(I18nService.Instance["Main_Welcome"], 1500);
            }
        }
    }

    [RelayCommand]
    private async Task LaunchGameAsync()
    {
        if (_configService == null) return;
        var gamePath = _configService.Config.GamePath;
        if (string.IsNullOrEmpty(gamePath) || (_gamePathService != null && !_gamePathService.IsValidGamePath(gamePath)))
        {
            return;
        }

        var exePath = System.IO.Path.Combine(gamePath, "MuseDash.exe");
        if (!System.IO.File.Exists(exePath)) return;

        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainWindow = desktop.MainWindow;
            if (mainWindow != null)
            {
                var confirm = await MdModManager.Views.LaunchGameConfirmDialog.ShowDialogAsync(mainWindow, _configService);
                if (!confirm) return;
            }
        }

        if (!await HandleLaunchModUpdatesAsync())
        {
            return;
        }

        await StopRunningGameAsync();
        if (!RemoveLaunchCleanupMods(gamePath))
        {
            return;
        }

        try
        {
            // 如果是在 Steam 目录下，直接通过 Steam 协议启动，可以避免游戏被 Steam 的 DRM 强制关闭并重新拉起
            if (gamePath.Contains("steamapps", System.StringComparison.OrdinalIgnoreCase))
            {
                string steamUrl = "steam://rungameid/774171";
                if (_configService.Config.IsOriginalModeEnabled)
                {
                    steamUrl += "//--no-mods";
                }
                else if (_configService.Config.HideConsoleOnLaunch)
                {
                    steamUrl += "//--melonloader.hideconsole";
                }

                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = steamUrl,
                    UseShellExecute = true
                });
            }
            else
            {
                var startInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exePath,
                    WorkingDirectory = gamePath,
                    UseShellExecute = true
                };

                if (_configService.Config.IsOriginalModeEnabled)
                {
                    startInfo.Arguments = "--no-mods";
                }
                else if (_configService.Config.HideConsoleOnLaunch)
                {
                    startInfo.Arguments = "--melonloader.hideconsole";
                }

                System.Diagnostics.Process.Start(startInfo);
            }
        }
        catch (System.Exception ex)
        {
            System.Console.WriteLine($"Error starting process: {ex.Message}");
        }

        // 按钮冷却保护
        await Task.Delay(3000);
    }

    private async Task<bool> HandleLaunchModUpdatesAsync()
    {
        if (_modUpdateService == null || _notificationService == null || _configService == null)
            return true;

        IReadOnlyList<ModUpdateCandidate> updates;
        try
        {
            updates = await _modUpdateService.GetLaunchUpdateCandidatesAsync(forceRefresh: true);
            ModManager?.SetUpdateBadge(updates.Select(update => update.Mod));
        }
        catch (Exception ex)
        {
            System.Console.WriteLine($"[LaunchGame] Mod update check failed: {ex.Message}");
            return true;
        }

        if (!_modUpdateService.ShouldShowLaunchUpdatePrompt(updates))
            return true;

        if (Avalonia.Application.Current?.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop ||
            desktop.MainWindow is not MdModManager.Views.MainWindow mainWindow)
        {
            return true;
        }

        var (result, dontShowAgain) = await MdModManager.Views.LaunchModUpdateDialog.ShowDialogAsync(mainWindow, updates);
        if (dontShowAgain)
        {
            await _modUpdateService.DismissLaunchUpdatePromptAsync(updates);
        }

        if (result == MdModManager.Views.LaunchModUpdateDialogResult.Cancel)
            return false;

        if (result == MdModManager.Views.LaunchModUpdateDialogResult.Continue)
            return true;

        DownloadNotification? notification = null;
        try
        {
            await StopRunningGameAsync();
            notification = _notificationService.ShowPersistentProgress(I18nService.Instance["Main_Updating"]);
            await _modUpdateService.UpdateModsAsync(updates);
            _notificationService.ShowSuccess(I18nService.Instance["Main_Updated"]);
            return true;
        }
        catch (Exception ex)
        {
            System.Console.WriteLine($"[LaunchGame] Auto mod update failed: {ex}");
            _notificationService.ShowFailure(I18nService.Instance["Main_UpdateError"], ex.Message);
            return false;
        }
        finally
        {
            if (CurrentPage is ModManagerViewModel mods)
                await mods.InitializeAsync();
            else if (ModManager != null)
                _ = ModManager.RefreshUpdateBadgeAsync();
            if (notification != null)
            {
                _notificationService.RemoveNotification(notification);
            }
        }
    }

    private bool RemoveLaunchCleanupMods(string gamePath)
    {
        var modsPath = System.IO.Path.Combine(gamePath, "Mods");
        if (!System.IO.Directory.Exists(modsPath))
            return true;

        var deletedItems = new List<string>();
        foreach (var modName in LaunchCleanupModNames)
        {
            foreach (var fileName in new[] { $"{modName}.dll", $"{modName}.dll.disabled" })
            {
                try
                {
                    var filePath = FindExactChildFile(modsPath, fileName);
                    if (filePath == null)
                        continue;

                    System.IO.File.Delete(filePath);
                    deletedItems.Add(fileName);
                }
                catch (System.Exception ex)
                {
                    var message = string.Format(I18nService.Instance["Main_File"], fileName, ex.Message);
                    System.Console.WriteLine($"[LaunchGame] {message}");
                    _notificationService?.ShowFailure(I18nService.Instance["Main_Clean"], message);
                    return false;
                }
            }

            try
            {
                var directoryPath = FindExactChildDirectory(modsPath, modName);
                if (directoryPath == null)
                    continue;

                System.IO.Directory.Delete(directoryPath, recursive: true);
                deletedItems.Add(modName);
            }
            catch (System.Exception ex)
            {
                var message = string.Format(I18nService.Instance["Main_Mod"], modName, ex.Message);
                System.Console.WriteLine($"[LaunchGame] {message}");
                _notificationService?.ShowFailure(I18nService.Instance["Main_Clean"], message);
                return false;
            }
        }

        if (deletedItems.Count > 0)
        {
            System.Console.WriteLine($"[LaunchGame] 已清理启动前冲突模组：{string.Join(", ", deletedItems)}");
        }

        return true;
    }

    private static string? FindExactChildFile(string directoryPath, string fileName)
    {
        return System.IO.Directory.EnumerateFiles(directoryPath)
            .FirstOrDefault(path => System.IO.Path.GetFileName(path).Equals(fileName, StringComparison.Ordinal));
    }

    private static string? FindExactChildDirectory(string directoryPath, string directoryName)
    {
        return System.IO.Directory.EnumerateDirectories(directoryPath)
            .FirstOrDefault(path => System.IO.Path.GetFileName(path).Equals(directoryName, StringComparison.Ordinal));
    }

    private static async Task StopRunningGameAsync()
    {
        try
        {
            var processes = System.Diagnostics.Process.GetProcessesByName("MuseDash")
                .Where(p => p.Id != Environment.ProcessId);
            bool killedAny = false;
            foreach (var process in processes)
            {
                if (!process.HasExited)
                {
                    process.Kill();
                    killedAny = true;
                }
            }
            if (killedAny)
            {
                await Task.Delay(1500); // 给进程留出关闭的时间
            }
        }
        catch (System.Exception ex)
        {
            System.Console.WriteLine($"Error killing process: {ex.Message}");
        }
    }

    internal async void OpenResource(SharedResource resource)
    {
        if (!_isInitialized)
        {
            _pendingResource = resource;
            return;
        }
        try
        {
            switch (resource.Kind)
            {
                case "chart":
                    CleanupCurrentPage();
                    var zone = Ioc.Default.GetRequiredService<TimingZoneViewModel>();
                    CurrentPage = zone;
                    await zone.OpenSharedAsync(resource.Id, _currentPageCts!.Token);
                    break;
                case "mod":
                    await OpenModsAsync(true, sharedId: resource.Id);
                    break;
                case "replay":
                    CleanupCurrentPage();
                    CurrentPage = new ReplayHubViewModel { SharedId = resource.Id };
                    break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            RuntimeLog.Write("Share", ex.GetType().Name);
            _notificationService?.ShowInfo(I18nService.Instance["Share_OpenFailed"]);
        }
    }

    internal void OpenSponsorFromLink()
    {
        if (!_isInitialized)
        {
            _pendingSponsor = true;
            return;
        }
        if (CurrentPage is not SponsorViewModel && NavigateToSponsorCommand.CanExecute(null))
            NavigateToSponsorCommand.Execute(null);
    }

    [RelayCommand]
    private async Task NavigateHomeAsync()
    {
        if (CurrentPage is WelcomeViewModel) return;
        CleanupCurrentPage();
        var home = Ioc.Default.GetRequiredService<WelcomeViewModel>();
        CurrentPage = home;
        await home.InitializeAsync();
    }

    [RelayCommand]
    private async Task NavigateToSponsorAsync(object? parameter)
    {
        if (CurrentPage is SponsorViewModel) return;
        CleanupCurrentPage();

        var vm = Ioc.Default.GetRequiredService<SponsorViewModel>();
        vm.IsBackButtonVisible = (parameter as string) == "Welcome" || (parameter is bool b && b);
        CurrentPage = vm;
        await vm.InitializeAsync();
    }

    [RelayCommand]
    private void SelectSettings(string category)
    {
        if (SettingsPage is { } current)
        {
            current.SelectCategory(category);
            return;
        }

        CleanupCurrentPage();
        var vm = Ioc.Default.GetRequiredService<SettingsViewModel>();
        vm.SelectCategory(category);
        CurrentPage = vm;
    }

    [RelayCommand]
    private void NavigateToSettings()
    {
        if (SettingsPage == null) SelectSettings("Run");
    }

    [RelayCommand]
    private async Task NavigateToAccountAsync()
    {
        Social.Close();
        await EnsureAccountPage().SelectSectionCommand.ExecuteAsync("Profile");
    }

    internal AccountViewModel EnsureAccountPage()
    {
        if (AccountPage is { } current) return current;
        CleanupCurrentPage();

        var vm = Ioc.Default.GetRequiredService<AccountViewModel>();
        CurrentPage = vm;
        return vm;
    }


    private static bool IsAlbumCollectionSectionPage(object? page)
    {
        return page is AlbumCollectionViewModel
            or AlbumDetailViewModel
            or CommunityCategoryDetailViewModel;
    }

    public void CleanupCurrentPage()
    {

        Ioc.Default.GetRequiredService<ChartDownloadViewModel>().StopPlayback();
        var isLeavingAlbumCollectionSection = IsAlbumCollectionSectionPage(CurrentPage);
        if (isLeavingAlbumCollectionSection)
        {
            if (CurrentPage is AlbumDetailViewModel albumDetailVm)
                albumDetailVm.ReleaseResources();
            else if (CurrentPage is CommunityCategoryDetailViewModel communityDetailVm)
                communityDetailVm.ReleaseResources();

            Ioc.Default.GetRequiredService<AlbumCollectionViewModel>().ReleaseResources();
            ViewLocator.ClearCache(); // 彻底清理视图单例，释放内存
        }
        _currentPageCts?.Cancel();
        _currentPageCts = new CancellationTokenSource();
        
        if (CurrentPage is ManagementViewModel management) management.Dispose();
        if (CurrentPage is ChartManagerViewModel chartVm)
            chartVm.Dispose();
        else if (CurrentPage is ReplayManagerViewModel replayVm)
            replayVm.Dispose();
        else if (CurrentPage is GlobalChartSearchViewModel globalSearchVm)
            globalSearchVm.Dispose();
        else if (CurrentPage is OnlineLobbyViewModel onlineLobbyVm)
            onlineLobbyVm.Dispose();
        else if (CurrentPage is AccountViewModel accountVm)
            accountVm.Cleanup(); // 离开账号页时释放多余记录，节省内存
        else if (CurrentPage is DraftsViewModel drafts)
            drafts.Dispose();
    }

    [RelayCommand]
    private Task NavigateToModManagerAsync() => OpenModsAsync(download: false);

    [RelayCommand]
    private async Task NavigateToConfigManagerAsync()
    {
        CleanupCurrentPage();

        System.Console.WriteLine("[调试] 正在导航至配置管理器...");
        var vm = Ioc.Default.GetRequiredService<ConfigManagerViewModel>();
        System.Console.WriteLine("[调试] ConfigManagerViewModel 已解析。");
        CurrentPage = vm;
        System.Console.WriteLine("[调试] CurrentPage 已更新。");
        await vm.InitializeAsync(_currentPageCts!.Token);
        System.Console.WriteLine("[调试] ConfigManagerViewModel InitializeAsync 已完成。");
    }

    [RelayCommand]
    private async Task NavigateToChartManagerAsync()
    {
        CleanupCurrentPage();

        var vm = Ioc.Default.GetRequiredService<ChartManagerViewModel>();
        CurrentPage = vm;
        await vm.InitializeAsync(_currentPageCts!.Token);
    }

    [RelayCommand]
    private async Task NavigateToReplayManagerAsync()
    {
        CleanupCurrentPage();
        var vm = Ioc.Default.GetRequiredService<ReplayManagerViewModel>();
        CurrentPage = vm;
        await vm.InitializeAsync(_currentPageCts!.Token);
    }

    [RelayCommand]
    private async Task NavigateToChartDownloadAsync()
    {
        CleanupCurrentPage();

        var vm = Ioc.Default.GetRequiredService<ChartDownloadViewModel>();
        CurrentPage = vm;
        await vm.InitializeAsync(_currentPageCts!.Token);
    }

    [RelayCommand]
    private async Task NavigateToTimingZoneAsync()
    {
        CleanupCurrentPage();
        var vm = Ioc.Default.GetRequiredService<TimingZoneViewModel>();
        CurrentPage = vm;
        await vm.InitializeAsync(_currentPageCts!.Token);
    }

    [RelayCommand]
    private async Task NavigateToDraftsAsync()
    {
        CleanupCurrentPage();
        var drafts = new DraftsViewModel();
        CurrentPage = drafts;
        await drafts.RefreshAsync();
    }

    [RelayCommand]
    private void NavigateToReplayHub()
    {
        if (CurrentPage is ReplayHubViewModel) return;
        CleanupCurrentPage();
        CurrentPage = new ReplayHubViewModel();
    }

    internal void PreviewReplayUpload(string file)
    {
        CleanupCurrentPage();
        CurrentPage = new UploadPaneViewModel { IsReplay = true, InitialReplay = file };
    }

    [RelayCommand]
    private void UploadFromSidebar(string? category)
    {
        if (CurrentPage is UploadPaneViewModel) return;
        CleanupCurrentPage();
        CurrentPage = new UploadPaneViewModel { IsReplay = category == "Replay", IsMod = category == "Mod", IsPack = category == "Pack" };
    }

    [RelayCommand]
    public async Task NavigateToGlobalChartSearchAsync()
    {
        CleanupCurrentPage();

        var vm = Ioc.Default.GetRequiredService<GlobalChartSearchViewModel>();
        CurrentPage = vm;
        await vm.InitializeAsync(_currentPageCts!.Token);
    }

    [RelayCommand]
    private async Task NavigateToOnlineLobbyAsync()
    {
        CleanupCurrentPage();

        var vm = Ioc.Default.GetRequiredService<OnlineLobbyViewModel>();
        CurrentPage = vm;
        await vm.InitializeAsync(_currentPageCts!.Token);
    }

    [RelayCommand]
    public async Task NavigateToTutorialAsync()
    {
        CleanupCurrentPage();

        var vm = Ioc.Default.GetRequiredService<TutorialViewModel>();
        CurrentPage = vm;

        // 点击后清除红点提示
        if (ShowTutorialBadge)
        {
            await DismissBadgeAsync("Tutorial");
            ShowTutorialBadge = false;
        }
    }

    [RelayCommand]
    private async Task NavigateToDownloadManagerAsync()
    {
        var prevPageTypeName = CurrentPage?.GetType().Name;
        CleanupCurrentPage();

        var vm = Ioc.Default.GetRequiredService<DownloadManagerViewModel>();
        vm.PreviousPageType = prevPageTypeName;
        vm.OnRequestBack += () => 
        {
            // 根据来源页面类型，调用对应的导航方法重新加载
            switch (vm.PreviousPageType)
            {
                case nameof(AlbumCollectionViewModel):
                    _ = NavigateToAlbumCollectionAsync();
                    break;
                case nameof(ChartDownloadViewModel):
                    _ = NavigateToChartDownloadAsync();
                    break;
                case nameof(TimingZoneViewModel):
                    _ = NavigateToTimingZoneAsync();
                    break;
                case nameof(GlobalChartSearchViewModel):
                    _ = NavigateToGlobalChartSearchAsync();
                    break;
                default:
                    // 兜底：回到谱面下载
                    _ = NavigateToChartDownloadAsync();
                    break;
            }
        };
        CurrentPage = vm;
        await Task.CompletedTask;
    }

    [RelayCommand]
    private async Task NavigateToAlbumCollectionAsync()
    {
        CleanupCurrentPage();


        var vm = Ioc.Default.GetRequiredService<AlbumCollectionViewModel>();
        CurrentPage = vm;
        await vm.InitializeAsync();
    }

    [ObservableProperty]
    private IReadOnlyList<NoticeInfo> _newsNotices = [];

    // 设置有独立的内容层。先切换可见性，避免在首帧同步拆除整页卡片。
    [ObservableProperty] private object? _pageContent;

    partial void OnCurrentPageChanged(object? value)
    {
        if (value is WelcomeViewModel home) home.SetAnnouncements(NewsNotices);
        if (value is SettingsViewModel settings)
        {
            if (PageContent != null)
                Avalonia.Threading.DispatcherTimer.RunOnce(() =>
                {
                    if (ReferenceEquals(settings, CurrentPage)) PageContent = null;
                }, TimeSpan.FromMilliseconds(280), Avalonia.Threading.DispatcherPriority.Background);
            return;
        }
        PageContent = value;
    }

    partial void OnNewsNoticesChanged(IReadOnlyList<NoticeInfo> value)
    {
        if (CurrentPage is WelcomeViewModel home) home.SetAnnouncements(value);
    }

    private async Task TryShowAnnouncementAsync()
    {
        if (_announcementService == null || _configService == null) return;

        var notices = await _announcementService.GetLatestAnnouncementsAsync();
        NewsNotices = notices?.Where(x => x.IsEnabled && !string.IsNullOrWhiteSpace(x.Title)).Reverse().ToArray() ?? [];
        if (notices is { Count: > 0 })
            await Views.NoticePanel.AnnouncementsAsync(_configService, notices);
    }

    [RelayCommand]
    private async Task ToggleSidebarAsync()
    {
        // 切换侧边栏展开与折叠状态并保存偏好
        IsSidebarExpanded = !IsSidebarExpanded;
        if (_configService != null)
        {
            _configService.Config.IsSidebarExpanded = IsSidebarExpanded;
            await _configService.SaveAsync();
        }
    }



    // ──────────────────────────────────────────────────────────
    //  可复用的红点提示系统
    //  使用方法：
    //  1. 在 AppConfig.DismissedBadges 中存储 "版本号:标记名"
    //  2. 添加 [ObservableProperty] bool _showXxxBadge
    //  3. 在 InitializeBadges() 中调用 ShouldShowBadge("标记名")
    //  4. 在对应的 Navigate 方法中调用 DismissBadgeAsync("标记名")
    // ──────────────────────────────────────────────────────────

    private static string CurrentAppVersion => UpdateService.CurrentVersion.TrimStart('v');

    /// <summary>初始化所有红点提示状态</summary>
    private void InitializeBadges()
    {
        // 1.3.3 版本不需要显示说明页红点
        ShowTutorialBadge = false;

        // 未来版本可以在这里继续添加，例如:
        // ShowSettingsBadge = ShouldShowBadge("Settings");
    }

    /// <summary>判断指定标记在当前版本是否应该显示红点</summary>
    private bool ShouldShowBadge(string badgeName)
    {
        if (_configService == null) return false;
        var key = $"{CurrentAppVersion}:{badgeName}";
        return !_configService.Config.DismissedBadges.Contains(key);
    }

    /// <summary>标记指定红点为已读，并持久化到配置文件</summary>
    private async Task DismissBadgeAsync(string badgeName)
    {
        if (_configService == null) return;
        var key = $"{CurrentAppVersion}:{badgeName}";
        if (!_configService.Config.DismissedBadges.Contains(key))
        {
            _configService.Config.DismissedBadges.Add(key);
            await _configService.SaveAsync();
        }
    }
}
