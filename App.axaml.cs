using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data.Core;
using Avalonia.Data.Core.Plugins;
using Avalonia.Markup.Xaml;
using CommunityToolkit.Mvvm.DependencyInjection;
using MdModManager.Services;
using MdModManager.ViewModels;
using MdModManager.Views;
using MdModManager.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MdModManager;

public partial class App : Application
{
    public override void Initialize()
    {
        AppFonts.Register();
        AvaloniaXamlLoader.Load(this);
        DialogScrim.Register();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        ConfigureServices();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var configService = Ioc.Default.GetService<IConfigService>();
            if (configService != null)
            {
                configService.Load();
                MuseDashAccountService.Configure(configService);
                
                // 初始化多语言
                I18nService.Instance.LoadLanguage(configService.Config.Language);
            }

            RuntimeLog.Reset();
            LocalAccountPreferences.RemoveLegacyPasswords(System.IO.Path.Combine(RuntimeLog.DefaultLogDirectory, "Timing"));
            RuntimeLog.Write("App", "基础启动配置完成，准备创建主窗口。");

            var mainWindow = new MainWindow();
            RuntimeLog.Write("App", "主窗口 XAML 已创建，准备解析主界面数据。");

            mainWindow.DataContext = Ioc.Default.GetRequiredService<MainWindowViewModel>();
            RuntimeLog.Write("App", "主界面数据已解析，准备显示主窗口。");

            EditorUsage? usage = null;
            desktop.MainWindow = mainWindow;

            // 所有网络、注册表和磁盘扫描都等窗口打开后执行，避免其中任一项卡住首帧。
            mainWindow.Opened += async (s, e) =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(Program.RendererReady, Avalonia.Threading.DispatcherPriority.Background);
                if (configService != null && !await FirstLaunchDialog.ConfirmAsync(mainWindow, configService))
                {
                    if (mainWindow.IsVisible) mainWindow.Close();
                    return;
                }
                if (!mainWindow.IsVisible) return;

                RuntimeLog.Write("App", "主窗口已打开，开始后台初始化。");
                Bootstrapper.StartModUpdateListener();
                TimingUploadPage.StartSharing();
                usage = new EditorUsage(editor: false);
                _ = InitializeMainWindowAsync(mainWindow);
                _ = RunDeferredStartupAsync(desktop);
            };

            desktop.Exit += (s, e) =>
            {
                usage?.Dispose();
                TimingUploadPage.Close();
                Ioc.Default.GetService<IUpdateService>()?.ApplyPendingUpdate();
            };
        }
        else
        {
            RuntimeLog.Reset();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static async System.Threading.Tasks.Task RunDeferredStartupAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            ZoneDiskBudget.Check();
            var mirrorDomainService = Ioc.Default.GetService<IMirrorDomainService>();
            if (mirrorDomainService != null)
            {
                await System.Threading.Tasks.Task.Run(mirrorDomainService.Initialize);
                _ = mirrorDomainService.RefreshFromRemoteIfNeededAsync();
            }

            var deepLinkService = Ioc.Default.GetRequiredService<DeepLinkService>();
            await System.Threading.Tasks.Task.Run(deepLinkService.SetupAsync);

            if (desktop.Args is { Length: > 0 })
            {
                deepLinkService.HandleStartupArgs(desktop.Args);
            }

            _ = Ioc.Default.GetService<IUpdateService>()?.CheckAndApplyUpdateAsync();
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("App", $"窗口打开后的初始化失败：{ex}");
        }
    }

    private static async System.Threading.Tasks.Task InitializeMainWindowAsync(MainWindow mainWindow)
    {
        try
        {
            if (mainWindow.DataContext is MainWindowViewModel viewModel)
            {
                RuntimeLog.Write("App", "开始初始化主界面内容。");
                await viewModel.InitializeAsync();
                RuntimeLog.Write("App", "主界面内容初始化完成。");
            }
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("App", $"主界面内容初始化失败：{ex}");
        }
    }

    private void ConfigureServices()
    {
        var services = new ServiceCollection();

        // ViewModels
        services.AddTransient<MainWindowViewModel>();
        services.AddTransient<MelonLoaderViewModel>();
        services.AddSingleton<ModManagerViewModel>();
        services.AddTransient<TutorialViewModel>();
        services.AddTransient<WelcomeViewModel>();
        services.AddTransient<SponsorViewModel>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<ConfigManagerViewModel>();
        services.AddTransient<ChartManagerViewModel>();
        services.AddTransient<ReplayManagerViewModel>();
        services.AddSingleton<ReplayService>();
        services.AddSingleton<ChartDownloadViewModel>();
        services.AddSingleton<TimingZoneViewModel>();
        services.AddTransient<GlobalChartSearchViewModel>();
        services.AddTransient<DownloadManagerViewModel>();
        services.AddTransient<AccountViewModel>();
        services.AddSingleton<AlbumCollectionViewModel>();
        services.AddTransient<AlbumDetailViewModel>();
        services.AddTransient<CommunityCategoryDetailViewModel>();
        services.AddTransient<OnlineLobbyViewModel>();

        // Services
        services.AddSingleton<IConfigService, ConfigService>();
        services.AddSingleton<IGamePathService, GamePathService>();
        services.AddSingleton<IMelonLoaderService, MelonLoaderService>();
        services.AddSingleton<IModCatalogService, ModCatalogService>();
        services.AddSingleton<ILocalModService, LocalModService>();
        services.AddSingleton<BetterMdConflictService>();
        services.AddSingleton<IModUpdateService, ModUpdateService>();
        services.AddSingleton<INotificationService, NotificationService>();
        services.AddSingleton<IConfigFileService, ConfigFileService>();
        services.AddSingleton<IChartService, ChartService>();
        services.AddSingleton<IChartIndexService, ChartIndexService>();
        services.AddSingleton<IChartDownloadService, ChartDownloadService>();
        services.AddSingleton<IDownloadManagerService, DownloadManagerService>();
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<ModStagingService>();
        services.AddSingleton<IUpdateService, UpdateService>();
        services.AddSingleton<IAnnouncementService, AnnouncementService>();
        services.AddSingleton<INewsService, NewsService>();
        services.AddSingleton<ISponsorService, SponsorService>();
        services.AddSingleton<IAlbumCollectionService, AlbumCollectionService>();
        services.AddTransient<IGlobalChartSearchService, GlobalChartSearchService>();
        services.AddSingleton<IMirrorDomainService, MirrorDomainService>();
        services.AddSingleton<IEnsembleLobbyService, EnsembleLobbyService>();

        services.AddSingleton<DeepLinkService>();

        Ioc.Default.ConfigureServices(services.BuildServiceProvider());
    }

    private void DisableAvaloniaDataAnnotationValidation()
    {
        var dataValidationPluginsToRemove =
            BindingPlugins.DataValidators.OfType<DataAnnotationsValidationPlugin>().ToArray();

        foreach (var plugin in dataValidationPluginsToRemove)
        {
            BindingPlugins.DataValidators.Remove(plugin);
        }
    }
}
