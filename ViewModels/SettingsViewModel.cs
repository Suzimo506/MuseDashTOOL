using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Services;
using MdModManager.Helpers;
using ICSharpCode.SharpZipLib.Zip;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace MdModManager.ViewModels;

/// <summary>
/// 设置页面的 ViewModel，管理全局配置
/// </summary>
public partial class SettingsViewModel : ObservableObject
{
    private readonly IConfigService _configService;
    private readonly IModCatalogService _modCatalog;
    private static readonly SemaphoreSlim CustomChartInstallerLock = new(1, 1);

    public bool IsEnglish => _configService.Config.Language == "en-US";

    [RelayCommand]
    private void ChooseLanguage(string locale)
    {
        if (locale is not ("zh-CN" or "en-US") || _configService.Config.Language == locale) return;
        _configService.Config.Language = locale;
        OnPropertyChanged(nameof(IsEnglish));
        I18nService.Instance.LoadLanguage(locale);
        _ = RefreshFontListAsync();
        _ = _configService.SaveAsync();
    }

    // 侧栏和内容直接从同一分类派生，切换面板时不经过默认页。
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMainPanelVisible), nameof(IsColorPanelVisible), nameof(IsMelonLoaderPanelVisible))]
    [NotifyPropertyChangedFor(nameof(IsRun), nameof(IsDownload), nameof(IsMedia), nameof(IsLanguage), nameof(IsCache))]
    [NotifyPropertyChangedFor(nameof(IsTeam))]
    private string _category = "Run";

    public bool IsMainPanelVisible => !IsColorPanelVisible && !IsMelonLoaderPanelVisible;
    public bool IsColorPanelVisible => Category == "Color";
    public bool IsMelonLoaderPanelVisible => Category == "MelonLoader";
    public bool IsRun => Category is "Run" or "MelonLoader";
    public bool IsDownload => Category == "Download";
    public bool IsCache => Category == "Cache";
    public bool IsMedia => Category == "Media";
    public bool IsLanguage => Category == "Language";
    public bool IsTeam => Category == "Team";

    public void SelectCategory(string category)
    {
        if (category is "Run" or "Download" or "Media" or "Color" or "Language" or "Cache" or "Team")
            Category = category;
        if (IsCache) _ = RefreshCacheAsync();
        if (IsTeam) _ = LoadTeamAsync();
        else StopTeamLoad();
    }

    // 可用透明效果列表
    [ObservableProperty]
    private string[] _transparencyModes = new[] { "无效果", "全透明", "Mica（云母）", "Acrylic（亚克力）" };

    // 可用字体列表
    public ObservableCollection<string> AvailableFonts { get; } = new() { AppFonts.DefaultLabel };

    private bool _isUpdatingFonts = false;

    private readonly INotificationService? _notificationService;
    
    // 撤回缓冲区，用于保存一键清除前的数据
    private string? _prevCustomThemeTextColor;
    private string? _prevRightPanelTextColor;
    private string? _prevCustomThemeColor;
    
    [ObservableProperty]
    private bool _canUndoReset = false;

    // ─────────────────────────────── 原有属性 ───────────────────────────────

    public MelonLoaderViewModel MelonLoaderVm { get; }

    public SettingsViewModel(IConfigService configService, MelonLoaderViewModel melonLoaderVm,
        IModCatalogService modCatalog, INotificationService? notificationService = null)
    {
        _configService = configService;
        _modCatalog = modCatalog;
        MelonLoaderVm = melonLoaderVm;
        MelonLoaderVm.OneClickInstallRequested += OnOneClickInstallRequested;
        _notificationService = notificationService ?? CommunityToolkit.Mvvm.DependencyInjection.Ioc.Default.GetService<INotificationService>();
        
    }

    /// <summary>永久关闭"下载不兼容 mod 确认弹窗"的开关</summary>
    public bool SuppressIncompatibleModWarning
    {
        get => _configService.Config.SuppressIncompatibleModWarning;
        set
        {
            if (_configService.Config.SuppressIncompatibleModWarning != value)
            {
                _configService.Config.SuppressIncompatibleModWarning = value;
                OnPropertyChanged();
                _ = _configService.SaveAsync();
            }
        }
    }

    // 是否开启搜索模糊匹配
    public bool EnableFuzzySearch
    {
        get => _configService.Config.EnableFuzzySearch;
        set
        {
            if (_configService.Config.EnableFuzzySearch != value)
            {
                _configService.Config.EnableFuzzySearch = value;
                OnPropertyChanged();
                _ = _configService.SaveAsync();
            }
        }
    }

    // 启用下载单谱查重提示
    public bool EnableDownloadDuplicateCheck
    {
        get => _configService.Config.EnableDownloadDuplicateCheck;
        set
        {
            if (_configService.Config.EnableDownloadDuplicateCheck != value)
            {
                _configService.Config.EnableDownloadDuplicateCheck = value;
                OnPropertyChanged();
                _ = _configService.SaveAsync();
            }
        }
    }

    // 启用批量下载去重提示
    public bool EnableBatchDownloadDuplicateCheck
    {
        get => _configService.Config.EnableBatchDownloadDuplicateCheck;
        set
        {
            if (_configService.Config.EnableBatchDownloadDuplicateCheck != value)
            {
                _configService.Config.EnableBatchDownloadDuplicateCheck = value;
                OnPropertyChanged();
                _ = _configService.SaveAsync();
            }
        }
    }


    /// <summary>自动翻译 Mod 详情信息的开关</summary>
    public bool AutoTranslateDescriptions
    {
        get => _configService.Config.AutoTranslateDescriptions;
        set
        {
            if (_configService.Config.AutoTranslateDescriptions != value)
            {
                _configService.Config.AutoTranslateDescriptions = value;
                OnPropertyChanged();
                _ = _configService.SaveAsync();
            }
        }
    }

    /// <summary>删除时不再显示确认弹窗</summary>
    public bool SuppressDeleteConfirmation
    {
        get => _configService.Config.SuppressDeleteConfirmation;
        set
        {
            if (_configService.Config.SuppressDeleteConfirmation != value)
            {
                _configService.Config.SuppressDeleteConfirmation = value;
                OnPropertyChanged();
                _ = _configService.SaveAsync();
            }
        }
    }

    /// <summary>谱面名称过长时滚动显示</summary>
    public bool EnableChartNameMarquee
    {
        get => _configService.Config.EnableChartNameMarquee;
        set
        {
            if (_configService.Config.EnableChartNameMarquee != value)
            {
                _configService.Config.EnableChartNameMarquee = value;
                OnPropertyChanged();
                _ = _configService.SaveAsync();
            }
        }
    }

    /// <summary>启动游戏时不再显示确认弹窗</summary>
    public bool SuppressLaunchGameConfirmation
    {
        get => _configService.Config.SuppressLaunchGameConfirmation;
        set
        {
            if (_configService.Config.SuppressLaunchGameConfirmation != value)
            {
                _configService.Config.SuppressLaunchGameConfirmation = value;
                OnPropertyChanged();
                _ = _configService.SaveAsync();
            }
        }
    }

    /// <summary>以原版启动游戏</summary>
    public bool IsOriginalModeEnabled
    {
        get => _configService.Config.IsOriginalModeEnabled;
        set
        {
            if (_configService.Config.IsOriginalModeEnabled != value)
            {
                _configService.Config.IsOriginalModeEnabled = value;
                if (value)
                {
                    // 原版启动时，隐藏控制台选项应关闭 (因为原版根本没有控制台)
                    HideConsoleOnLaunch = false;
                }
                OnPropertyChanged();
                _ = _configService.SaveAsync();
            }
        }
    }

    /// <summary>启动游戏时隐藏控制台</summary>
    public bool HideConsoleOnLaunch
    {
        get => _configService.Config.HideConsoleOnLaunch;
        set
        {
            if (_configService.Config.HideConsoleOnLaunch != value)
            {
                _configService.Config.HideConsoleOnLaunch = value;
                if (value)
                {
                    // 开启隐藏控制台时，应确保“以原版启动”是关闭的
                    IsOriginalModeEnabled = false;
                }
                OnPropertyChanged();
                _ = _configService.SaveAsync();
            }
        }
    }

    /// <summary>谱面试听音量</summary>
    public double ChartPreviewVolume
    {
        get => _configService.Config.ChartPreviewVolume;
        set
        {
            if (Math.Abs(_configService.Config.ChartPreviewVolume - value) > 0.001)
            {
                _configService.Config.ChartPreviewVolume = value;
                OnPropertyChanged();
                _ = _configService.SaveAsync();
            }
        }
    }

    /// <summary>是否解锁了隐藏的自定义背景功能</summary>
    public bool IsSecretBackgroundUnlocked
    {
        get => _configService.Config.IsSecretBackgroundUnlocked;
        set
        {
            if (_configService.Config.IsSecretBackgroundUnlocked != value)
            {
                _configService.Config.IsSecretBackgroundUnlocked = value;
                OnPropertyChanged();
                _ = _configService.SaveAsync();
            }
        }
    }

    /// <summary>自定义背景图路径</summary>
    public string CustomBackgroundImagePath
    {
        get => _configService.Config.CustomBackgroundImagePath;
        set
        {
            if (_configService.Config.CustomBackgroundImagePath != value)
            {
                _configService.Config.CustomBackgroundImagePath = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasBackgroundImage));
                _ = _configService.SaveAsync();
                NotifyMainWindow(mwVm => mwVm.UpdateBackground());
            }
        }
    }

    public bool HasBackgroundImage => !string.IsNullOrEmpty(CustomBackgroundImagePath);

    /// <summary>自定义背景图亮度 (0.1~1.0)</summary>
    public double CustomBackgroundOpacity
    {
        get => _configService.Config.CustomBackgroundOpacity;
        set
        {
            if (Math.Abs(_configService.Config.CustomBackgroundOpacity - value) > 0.001)
            {
                _configService.Config.CustomBackgroundOpacity = value;
                OnPropertyChanged();
                _ = _configService.SaveAsync();
                NotifyMainWindow(mwVm => mwVm.UpdateBackgroundBrightness());
            }
        }
    }

    /// <summary>隐藏模式下自定义的主题文字颜色</summary>
    public string CustomThemeTextColor
    {
        get => string.IsNullOrEmpty(_configService.Config.CustomThemeTextColor) ? "#" : _configService.Config.CustomThemeTextColor;
        set
        {
            var val = value ?? "";
            if (!val.StartsWith("#")) val = "#" + val;
            
            bool changed = _configService.Config.CustomThemeTextColor != val;
            bool neededPrefix = (value ?? "") != val;

            if (changed || neededPrefix)
            {
                _configService.Config.CustomThemeTextColor = val;
                OnPropertyChanged();
                _ = _configService.SaveAsync();
                NotifyMainWindow(mwVm => mwVm.UpdateThemeColors());
            }
        }
    }

    /// <summary>全局图标与控件主题色</summary>
    public string CustomThemeColor
    {
        get => string.IsNullOrEmpty(_configService.Config.CustomThemeColor) ? "#" : _configService.Config.CustomThemeColor;
        set
        {
            var val = value ?? "";
            if (!val.StartsWith("#")) val = "#" + val;
            
            bool changed = _configService.Config.CustomThemeColor != val;
            bool neededPrefix = (value ?? "") != val;

            if (changed || neededPrefix)
            {
                _configService.Config.CustomThemeColor = val;
                OnPropertyChanged();
                _ = _configService.SaveAsync();
                NotifyMainWindow(mwVm => mwVm.UpdateThemeColors());
            }
        }
    }

    /// <summary>右侧主面板文本颜色</summary>
    public string RightPanelTextColor
    {
        get => string.IsNullOrEmpty(_configService.Config.RightPanelTextColor) ? "#" : _configService.Config.RightPanelTextColor;
        set
        {
            var val = value ?? "";
            if (!val.StartsWith("#")) val = "#" + val;

            bool changed = _configService.Config.RightPanelTextColor != val;
            bool neededPrefix = (value ?? "") != val;

            if (changed || neededPrefix)
            {
                _configService.Config.RightPanelTextColor = val;
                OnPropertyChanged();
                _ = _configService.SaveAsync();
                NotifyMainWindow(mwVm => mwVm.UpdateThemeColors());
            }
        }
    }

    /// <summary>背景模糊程度</summary>
    public double BackgroundBlurRadius
    {
        get => _configService.Config.BackgroundBlurRadius;
        set
        {
            if (Math.Abs(_configService.Config.BackgroundBlurRadius - value) > 0.001)
            {
                _configService.Config.BackgroundBlurRadius = value;
                OnPropertyChanged();
                _ = _configService.SaveAsync();
                NotifyMainWindow(mwVm => mwVm.UpdateBackgroundBlurRadius());
            }
        }
    }

    // ─────────────────────────────── 新增：颜色面板属性 ───────────────────────────────

    /// <summary>窗口透明效果 (None / AcrylicBlur / Transparent)</summary>
    public string WindowTransparencyMode
    {
        get => _configService.Config.WindowTransparencyMode;
        set
        {
            if (_configService.Config.WindowTransparencyMode != value)
            {
                _configService.Config.WindowTransparencyMode = value;
                OnPropertyChanged();
                // 切换到任何模式时重置透明度为 1.0（无模式使用滑条）
                WindowOpacity = 1.0;
                
                _ = _configService.SaveAsync();
                NotifyMainWindow(mwVm => mwVm.UpdateTransparency());
            }
        }
    }

    /// <summary>窗口整体透明度</summary>
    public double WindowOpacity
    {
        get => _configService.Config.WindowOpacity;
        set
        {
            // 如果不可用，强制保持为 1.0
            if (!HasBackgroundImage) value = 1.0;

            if (Math.Abs(_configService.Config.WindowOpacity - value) > 0.001)
            {
                _configService.Config.WindowOpacity = value;
                OnPropertyChanged();
                _ = _configService.SaveAsync();
                NotifyMainWindow(mwVm => mwVm.UpdateWindowOpacity());
            }
        }
    }

    /// <summary>自定义字体名称（可能并非 Avalonia 可直接用的 FamilyName）</summary>
    public string CustomFontFamily
    {
        get => _configService.Config.CustomFontFamily;
        set
        {
            if (_configService.Config.CustomFontFamily != value)
            {
                _configService.Config.CustomFontFamily = value ?? "";
                OnPropertyChanged();
                
                // 通知 MainWindow 更新字体
                NotifyMainWindow(mwVm => mwVm.UpdateFontFamily());
                _ = _configService.SaveAsync();
            }
        }
    }

    /// <summary>字体 ComboBox 索引器</summary>
    public int SelectedFontIndex
    {
        get
        {
            if (string.IsNullOrEmpty(CustomFontFamily)) return 0;
            var idx = AvailableFonts.IndexOf(CustomFontFamily);
            return idx < 0 ? 0 : idx;
        }
        set
        {
            if (_isUpdatingFonts) return;
            if (value >= 0 && value < AvailableFonts.Count)
            {
                CustomFontFamily = value == 0 ? "" : AvailableFonts[value];
            }
        }
    }


    // ─────────────────────────────── 初始化 ───────────────────────────────

    /// <summary>初始化设置项显示</summary>
    public void Initialize()
    {
        System.Console.WriteLine($"[SettingsViewModel] Initialize start. IsMainPanel:{IsMainPanelVisible}, IsColor:{IsColorPanelVisible}");
        OnPropertyChanged(nameof(IsColorPanelVisible));
        OnPropertyChanged(nameof(IsMainPanelVisible));
        OnPropertyChanged(nameof(IsMelonLoaderPanelVisible));
        OnPropertyChanged(nameof(SuppressIncompatibleModWarning));
        OnPropertyChanged(nameof(EnableFuzzySearch));
        OnPropertyChanged(nameof(EnableDownloadDuplicateCheck));
        OnPropertyChanged(nameof(EnableBatchDownloadDuplicateCheck));
        OnPropertyChanged(nameof(CustomBackgroundImagePath));
        OnPropertyChanged(nameof(HasBackgroundImage));
        OnPropertyChanged(nameof(CustomBackgroundOpacity));
        OnPropertyChanged(nameof(WindowTransparencyMode));
        OnPropertyChanged(nameof(WindowOpacity));
        OnPropertyChanged(nameof(CustomFontFamily));
        OnPropertyChanged(nameof(SelectedFontIndex));
        OnPropertyChanged(nameof(BackgroundBlurRadius));
        OnPropertyChanged(nameof(IsOriginalModeEnabled));
        OnPropertyChanged(nameof(HideConsoleOnLaunch));
        
        // 从系统和本地目录加载字体列表
        _ = RefreshFontListAsync();
    }

    // ─────────────────────────────── 命令 ───────────────────────────────

    [RelayCommand]
    private async Task OpenMelonLoaderPanel()
    {
        Category = "MelonLoader";
        await MelonLoaderVm.InitializeAsync();
    }

    [RelayCommand]
    private void CloseMelonLoaderPanel() => Category = "Run";

    [RelayCommand]
    private Task OpenSetupAsync() => InstallCustomChartsFromGuideAsync();

    private async void OnOneClickInstallRequested()
    {
        CloseMelonLoaderPanel();
        await InstallCustomChartsFromGuideAsync();
    }

    public async Task InstallCustomChartsFromGuideAsync(bool startup = false)
    {
        if (!await CustomChartInstallerLock.WaitAsync(0))
        {
            _notificationService?.ShowInfo(I18nService.Instance["Settings_Busy"]);
            return;
        }

        try
        {
            await InstallCustomChartsCoreAsync(startup);
        }
        finally
        {
            CustomChartInstallerLock.Release();
        }
    }

    private async Task InstallCustomChartsCoreAsync(bool startup)
    {
        var gamePath = _configService.Config.GamePath;
        if (!new GamePathService().IsValidGamePath(gamePath))
        {
            _notificationService?.ShowFailure(I18nService.Instance["Settings_Setup"], I18nService.Instance["Settings_Game"]);
            return;
        }

        DownloadNotification? notification = null;
        try
        {
            var env = await Task.Run(() => CustomChartEnvironment.Inspect(gamePath));
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gamePath));
            var prompted = _configService.Config.ChartMigrationPromptedPaths ??= [];
            var first = !prompted.Contains(path,StringComparer.OrdinalIgnoreCase);
            if (startup && env.Ready && !first) return;
            var migration = await Task.Run(() => CustomChartMigrationService.HasSetupMigration(path));
            if (startup && env.Ready && !migration) return;
            if (Avalonia.Application.Current?.ApplicationLifetime is not
                Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner }) return;
            var dialog = new Views.CustomChartSetupDialog(env,migration);
            var accepted = await dialog.ShowDialog<bool>(owner);
            if (migration && first)
            {
                prompted.Add(path);
                await _configService.SaveAsync();
            }
            if (!accepted || gamePath != _configService.Config.GamePath) return;
            var mod = dialog.InstallBetterMd;
            var migrate = dialog.Migrate;
            var loader = !env.LoaderReady;
            if (loader || mod || migrate) EnsureGameClosed();
            if (loader || mod || !env.HasRuntime)
            {
                notification = _notificationService?.ShowPersistentProgress(I18nService.Instance["Settings_Check"]);
                void Report(string message,double progress)
                {
                    if (notification==null) return;
                    notification.Message=message;
                    notification.ProgressValue=progress;
                }
                using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(20));
                if (!env.HasRuntime || loader)
                {
                    var release=await ClientDownloads.ManifestAsync(timeout.Token);
                    ClientFile FileFor(string kind) => release.Setup.Single(file=>file.Kind==kind);
                    if (!env.HasRuntime) await DotNetRuntimeInstaller.EnsureInstalledAsync(FileFor("runtime"),Report);
                    if (loader) await InstallLoaderAsync(release,gamePath,Report,timeout.Token);
                }
                if (mod)
                {
                    Report(I18nService.Instance["BetterMD_Updating"], 0);
                    await BetterMdUpdate.InstallMissingAsync(path, _modCatalog, () => CheckInstallPath(gamePath),
                        version => Report($"正在下载 BetterMD {version}…", 0), timeout.Token);
                    Report("BetterMD 已安装", 100);
                }
                if (gamePath != _configService.Config.GamePath) return;
                var result = await Task.Run(() => CustomChartEnvironment.Inspect(gamePath));
                if (!result.LoaderReady || !result.HasRuntime || (mod && !result.HasBetterMd))
                    throw new InvalidOperationException("安装后仍有缺失项，请重新检查自制谱环境。");
                _notificationService?.ShowSuccess(result.HasBetterMd ? I18nService.Instance["Settings_Ready"] : "所选运行组件已安装");
            }
            if (migrate && gamePath==_configService.Config.GamePath)
            {
                EnsureGameClosed();
                if (notification!=null) notification.Message=I18nService.Instance["ChartMigration_Working"];
                var old = await CustomChartMigrationService.ConvertLegacyChartsAsync(path);
                var loose = await CustomChartMigrationService.MigrateLooseChartsAsync(path);
                int count=old.MigratedChartCount+loose.MigratedChartCount;
                int errors=old.Errors.Count+loose.Errors.Count;
                if (errors>0)
                {
                    RuntimeLog.Write("ChartMigration",string.Join("\n",old.Errors.Concat(loose.Errors)));
                    _notificationService?.ShowFailure("谱面迁移未全部完成",string.Format(I18nService.Instance["ChartMigration_Result"],count,errors));
                }
                else _notificationService?.ShowSuccess(string.Format(I18nService.Instance["Main_Converted"],count));
            }
        }
        catch (OperationCanceledException ex) when (ex.InnerException is System.ComponentModel.Win32Exception)
        {
            _notificationService?.ShowInfo(ex.Message);
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("SettingsViewModel", $"自制谱环境安装失败：{ex}");
            _notificationService?.ShowFailure(I18nService.Instance["Settings_Setup"], ex.Message);
        }
        finally
        {
            if (notification != null) _notificationService?.RemoveNotification(notification);
        }
    }

    private static void EnsureGameClosed()
    {
        var processes = System.Diagnostics.Process.GetProcessesByName("MuseDash");
        foreach (var process in processes) process.Dispose();
        if (processes.Length > 0)
            throw new InvalidOperationException("请先关闭 Muse Dash，再重试安装。");
    }

    private void CheckInstallPath(string gamePath)
    {
        if (gamePath!=_configService.Config.GamePath || !new GamePathService().IsValidGamePath(gamePath))
            throw new InvalidOperationException("游戏目录已变化，请重新安装。");
        EnsureGameClosed();
    }

    private async Task InstallLoaderAsync(ClientRelease release,string gamePath,Action<string,double> report,CancellationToken ct)
    {
        var files = CustomChartPackage.LoaderFiles(release,CustomChartEnvironment.Inspect(gamePath)).ToArray();
        if (files.Length==0) return;
        var folder=Directory.CreateTempSubdirectory("MuseDashTOOL-setup-");
        var archives = new List<(string Path,string Hash)>();
        try
        {
            long total = files.Sum(f=>f.Size), done = 0;
            foreach (var file in files)
            {
                var archive = Path.Combine(folder.FullName,$"component-{archives.Count}.zip");
                archives.Add((archive,file.Hash));
                await ClientDownloads.DownloadAsync(file,archive,p =>
                {
                    var progress=(done*100+p*file.Size)/total;
                    report($"正在准备 MelonLoader {file.Version}… {progress:F0}%",progress);
                },ct);
                done += file.Size;
            }
            report("正在校验并安装 MelonLoader",100);
            await Task.Run(() =>
            {
                CheckInstallPath(gamePath);
                CustomChartPackage.Install(archives,gamePath,CustomChartEnvironment.Inspect(gamePath),"melonloader");
            },ct);
        }
        finally
        {
            try { foreach (var archive in archives) File.Delete(archive.Path); folder.Delete(); }
            catch (Exception ex) { RuntimeLog.Write("SettingsViewModel",ex.Message); }
        }
    }

    [RelayCommand]
    private void SetTransparencyMode(string mode)
    {
        // Transparent/Mica/AcrylicBlur 与背景图不兼容（BackgroundAlpha 可以与图片共存）
        if (mode is "Transparent" or "Mica" or "AcrylicBlur" && HasBackgroundImage)
        {
            _notificationService?.ShowInfo(I18nService.Instance["Settings_Effect"]);
            return;
        }
        WindowTransparencyMode = mode ?? "None";
    }

    [RelayCommand]
    private async System.Threading.Tasks.Task SelectBackgroundImageAsync()
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainWindow = desktop.MainWindow;
            if (mainWindow != null)
            {
                var storageProvider = mainWindow.StorageProvider;
                var files = await storageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
                {
                    Title = "选择自定义背景图片",
                    AllowMultiple = false,
                    FileTypeFilter = new[]
                    {
                        new Avalonia.Platform.Storage.FilePickerFileType("Images")
                        {
                            Patterns = new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp" }
                        }
                    }
                });

                if (files.Count > 0)
                {
                    // 导入图片时自动关闭 Transparent/Mica/Acrylic（与背景图不兼容）
                    if (WindowTransparencyMode is "Transparent" or "Mica" or "AcrylicBlur")
                        WindowTransparencyMode = "None";
                    CustomBackgroundImagePath = files[0].Path.LocalPath;
                }
            }
        }
    }

    [RelayCommand]
    private void ClearBackgroundImage() => CustomBackgroundImagePath = string.Empty;

    [RelayCommand]
    private void SetSolidColorBackground()
    {
        // 预留
    }


    [RelayCommand]
    private async System.Threading.Tasks.Task OpenAuthorHomepageAsync()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "https://space.bilibili.com/289883561?spm_id_from=333.1007.0.0",
                UseShellExecute = true
            });
        }
        catch (System.Exception ex)
        {
            System.Console.WriteLine($"无法打开作者主页: {ex.Message}");
        }
    }

    [RelayCommand]
    private void ResetColors()
    {
        // 保存当前值以便撤回
        _prevCustomThemeTextColor = CustomThemeTextColor;
        _prevRightPanelTextColor = RightPanelTextColor;
        _prevCustomThemeColor = CustomThemeColor;
        CanUndoReset = true;

        CustomThemeTextColor = string.Empty;
        RightPanelTextColor = string.Empty;
        CustomThemeColor = string.Empty;
        
        // 通知配置保存
        _ = _configService.SaveAsync();
        
        // 通知 UI 更新，虽然属性 Setter 已经做了，但显式重置一下依赖项
        OnPropertyChanged(nameof(CustomThemeTextColor));
        OnPropertyChanged(nameof(RightPanelTextColor));
        OnPropertyChanged(nameof(CustomThemeColor));
        
        // 如果 MainWindowViewModel 有监听这些，可以调用通知
        NotifyMainWindow(mwVm => mwVm.UpdateThemeColors());
    }

    [RelayCommand]
    private void UndoColors()
    {
        if (!CanUndoReset) return;

        CustomThemeTextColor = _prevCustomThemeTextColor ?? string.Empty;
        RightPanelTextColor = _prevRightPanelTextColor ?? string.Empty;
        CustomThemeColor = _prevCustomThemeColor ?? string.Empty;

        CanUndoReset = false;

        _ = _configService.SaveAsync();
        
        OnPropertyChanged(nameof(CustomThemeTextColor));
        OnPropertyChanged(nameof(RightPanelTextColor));
        OnPropertyChanged(nameof(CustomThemeColor));

        NotifyMainWindow(mwVm => mwVm.UpdateThemeColors());
    }

    [RelayCommand]
    private async System.Threading.Tasks.Task ImportFontAsync()
    {
        if (Environment.OSVersion.Version < new Version(10, 0, 17134))
        {
            _notificationService?.ShowFailure(I18nService.Instance["Import_Failed"], I18nService.Instance["Settings_Windows"]);
            return;
        }

        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainWindow = desktop.MainWindow;
            if (mainWindow != null)
            {
                var storageProvider = mainWindow.StorageProvider;
                var files = await storageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
                {
                    Title = "选择字体文件或压缩包",
                    AllowMultiple = true,
                    FileTypeFilter = new[]
                    {
                        new Avalonia.Platform.Storage.FilePickerFileType("Fonts & Archives")
                        {
                            Patterns = new[] { "*.ttf", "*.otf", "*.ttc", "*.zip" }
                        }
                    }
                });

                if (files.Count > 0)
                {
                    var filePaths = files.Select(f => f.Path.LocalPath).ToList();
                    await ImportFontsFromFilesAsync(filePaths);
                }
            }
        }
    }

    public async System.Threading.Tasks.Task ImportFontsFromFilesAsync(List<string> filePaths)
    {
        if (Environment.OSVersion.Version < new Version(10, 0, 17134))
        {
            _notificationService?.ShowFailure(I18nService.Instance["Import_Failed"], I18nService.Instance["Settings_Windows"]);
            return;
        }

        bool hasImported = false;

        // 1. Prepare a persistent staging folder (NOT cleaned up before install)
        var stagingDir = Path.Combine(Path.GetTempPath(), "MdModManager_FontStage");
        if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true);
        Directory.CreateDirectory(stagingDir);

        var fontFiles = new List<string>();

        await System.Threading.Tasks.Task.Run(() =>
        {
            foreach (var path in filePaths)
            {
                if (!File.Exists(path)) continue;

                var ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext == ".ttf" || ext == ".otf" || ext == ".ttc")
                {
                    var dest = Path.Combine(stagingDir, Path.GetFileName(path));
                    File.Copy(path, dest, overwrite: true);
                    fontFiles.Add(dest);
                }
                else if (ext == ".zip")
                {
                    using var fs = File.OpenRead(path);
                    using var zf = new ICSharpCode.SharpZipLib.Zip.ZipFile(fs);
                    foreach (ZipEntry zipEntry in zf)
                    {
                        if (!zipEntry.IsFile) continue;
                        var entryName = zipEntry.Name;
                        var entryExt = Path.GetExtension(entryName).ToLowerInvariant();
                        if (entryExt == ".ttf" || entryExt == ".otf" || entryExt == ".ttc")
                        {
                            var dest = Path.Combine(stagingDir, Path.GetFileName(entryName));
                            using var zipStream = zf.GetInputStream(zipEntry);
                            using var streamWriter = File.Create(dest);
                            zipStream.CopyTo(streamWriter);
                            fontFiles.Add(dest);
                        }
                    }
                }
            }
        });

        if (fontFiles.Count > 0)
        {
            int installedCount = 0;

            // Per-user font install: no admin/UAC needed on Windows 10 1803+
            // Destination: %LOCALAPPDATA%\Microsoft\Windows\Fonts
            // Registry:    HKCU\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts
            var userFontsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Windows", "Fonts");
            Directory.CreateDirectory(userFontsDir);

            await System.Threading.Tasks.Task.Run(() =>
            {
                using var regKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts", writable: true);

                foreach (var fontFile in fontFiles)
                {
                    try
                    {
                        string fileName = Path.GetFileName(fontFile);
                        string fontName = Path.GetFileNameWithoutExtension(fontFile);
                        string dest = Path.Combine(userFontsDir, fileName);

                        // Copy font to user fonts directory
                        File.Copy(fontFile, dest, overwrite: true);

                        // Register in HKCU (per-user, no admin needed)
                        if (regKey != null)
                        {
                            string regName = $"{fontName} (TrueType)";
                            regKey.SetValue(regName, dest, Microsoft.Win32.RegistryValueKind.String);
                        }

                        installedCount++;
                    }
                    catch (Exception ex)
                    {
                        System.Console.WriteLine($"[Font] Failed to install {fontFile}: {ex.Message}");
                    }
                }
            });

            if (installedCount > 0)
                hasImported = true;
            else
                _notificationService?.ShowFailure(I18nService.Instance["Settings_FontFailed"], I18nService.Instance["Settings_FontPath"]);
        }
        else
        {
            _notificationService?.ShowInfo(I18nService.Instance["Settings_NoFont"]);
        }

        // Cleanup staging dir AFTER all installs
        try
        {
            if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true);
        }
        catch { }

        if (hasImported)
        {
            await RefreshFontListAsync();
            Avalonia.Threading.Dispatcher.UIThread.Invoke(() =>
            {
                _notificationService?.ShowSuccess(string.Format(I18nService.Instance["Settings_FontCount"], fontFiles.Count));
            });
            NotifyMainWindow(mwVm => mwVm.UpdateFontFamily());
        }
    }

    private async System.Threading.Tasks.Task RefreshFontListAsync()
    {
        var fonts = new HashSet<string>();
        var excludedFonts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Marlett", "Webdings", "Wingdings", "Wingdings 2", "Wingdings 3",
            "Symbol", "Segoe Fluent Icons", "Segoe MDL2 Assets", "HoloLens MDL2 Assets",
            "Bookshelf Symbol 7", "MS Reference Specialty", "MT Extra"
        };

        // 使用 Avalonia 内部的方法获取系统正确注册的实际字体家族名称（如 "微软雅黑" 而非 "msyh"）
        try
        {
            var systemFonts = Avalonia.Media.FontManager.Current.SystemFonts;
            foreach (var f in systemFonts)
            {
                if (!string.IsNullOrWhiteSpace(f.Name) && !excludedFonts.Contains(f.Name) && !f.Name.StartsWith("."))
                {
                    fonts.Add(f.Name);
                }
            }
        }
        catch (System.Exception ex)
        {
            System.Console.WriteLine($"Failed to get system fonts: {ex.Message}");
        }

        await System.Threading.Tasks.Task.CompletedTask; // no local folder scan needed, system fonts only

        Avalonia.Threading.Dispatcher.UIThread.Invoke(() =>
        {
            _isUpdatingFonts = true;
            AvailableFonts.Clear();
            AvailableFonts.Add(AppFonts.DefaultLabel);
            foreach (var f in fonts.OrderBy(f => f))
            {
                AvailableFonts.Add(f);
            }
            _isUpdatingFonts = false;
            OnPropertyChanged(nameof(SelectedFontIndex)); // Update Selection
            OnPropertyChanged(nameof(AvailableFonts)); // Update UI just in case
        });
    }

    // ─────────────────────────────── 内部辅助 ───────────────────────────────

    private static void NotifyMainWindow(System.Action<MainWindowViewModel> action)
    {
        var desktop = Avalonia.Application.Current?.ApplicationLifetime
            as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;
        if (desktop?.MainWindow?.DataContext is MainWindowViewModel mwVm)
            action(mwVm);
    }
}
