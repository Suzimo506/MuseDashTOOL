using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;
using MdModManager.Helpers;

namespace MdModManager.ViewModels;

public partial class MelonLoaderViewModel : ObservableObject
{
    private readonly IMelonLoaderService _melonLoaderService;

    [ObservableProperty]
    private ObservableCollection<GitHubRelease> _releases = new();

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRelease))]
    private GitHubRelease? _selectedRelease;

    public bool HasRelease => SelectedRelease != null;

    [ObservableProperty]
    private string _currentVersionText = "";

    [ObservableProperty]
    private bool _isLoadingReleases;

    [ObservableProperty]
    private bool _isInstalling;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemove))]
    private bool _hasLoaderFiles;

    public bool CanRemove => HasLoaderFiles && !IsActionProgressing;

    [ObservableProperty]
    private double _downloadProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemove))]
    private bool _isActionProgressing;


    private CancellationTokenSource? _installCts;
    private readonly IConfigService _configService;
    private readonly INotificationService _notificationService;
    public event Action? OneClickInstallRequested;

    public MelonLoaderViewModel(IMelonLoaderService melonLoaderService, IConfigService configService, INotificationService notificationService)
    {
        _melonLoaderService = melonLoaderService;
        _configService = configService;
        _notificationService = notificationService;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        RefreshCurrentVersion();
        if (IsActionProgressing || IsLoadingReleases) return;
        IsLoadingReleases = true;
        try
        {
            var releases = await _melonLoaderService.GetReleasesAsync(cancellationToken);
            Releases = new ObservableCollection<GitHubRelease>(releases);
            SelectedRelease = Releases.FirstOrDefault();
        }
        catch (OperationCanceledException)
        {
            // Ignore cancellation
        }
        finally
        {
            IsLoadingReleases = false;
        }
    }

    [RelayCommand]
    private Task RetryReleasesAsync() => InitializeAsync();

    private void RefreshCurrentVersion()
    {
        var version = _melonLoaderService.GetCurrentVersion();
        var root = _configService.Config.GamePath;
        HasLoaderFiles = !string.IsNullOrEmpty(version) || (!string.IsNullOrWhiteSpace(root) &&
            (System.IO.Directory.Exists(System.IO.Path.Combine(root, "MelonLoader")) ||
             new[] { "version.dll", "winhttp.dll", "winmm.dll", "dobby.dll" }
                 .Any(file => System.IO.File.Exists(System.IO.Path.Combine(root, file)))));
        CurrentVersionText = string.IsNullOrEmpty(version)
            ? I18nService.Instance[HasLoaderFiles ? "Loader_Unknown" : "Loader_NotInstalled"]
            : version;
    }

    [RelayCommand]
    private void Stop()
    {
        _installCts?.Cancel();
    }

    [RelayCommand]
    private async Task InstallAsync()
    {
        if (SelectedRelease == null) return;

        if (await ShowManualDownloadGuideAsync())
        {
            OneClickInstallRequested?.Invoke();
            return;
        }
        
        var asset = SelectedRelease.Assets.FirstOrDefault(a => a.Name != null && a.Name.Equals("MelonLoader.x64.zip", StringComparison.OrdinalIgnoreCase))
                    ?? SelectedRelease.Assets.FirstOrDefault(a => a.Name != null && a.Name.Equals("MelonLoader.x86.zip", StringComparison.OrdinalIgnoreCase))
                    ?? (SelectedRelease.Assets.Length > 0 ? SelectedRelease.Assets[0] : null);

        if (asset == null || string.IsNullOrEmpty(asset.DownloadUrl)) return;

        IsInstalling = true;
        IsActionProgressing = true;
        DownloadProgress = 0;
        _installCts = new CancellationTokenSource();


        try
        {
            var progress = new Progress<double>(p => DownloadProgress = p);

            var suzimoHost = MirrorDomainRegistry.GetSuzimoHostOrDefault();
            var downloadUrl = GitHubMirrorHelper.ApplyCustomMirror(asset.DownloadUrl, suzimoHost);

            await _melonLoaderService.InstallAsync(downloadUrl, progress, _installCts.Token);
            RefreshCurrentVersion();
            _notificationService.ShowSuccess(I18nService.Instance["Loader_Ready"]);
        }
        catch (OperationCanceledException)
        {
            _notificationService.ShowInfo(I18nService.Instance["Loader_Aborted"]);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Install failed: {ex.Message}");
            _notificationService.ShowFailure(I18nService.Instance["Loader_Failed"], ex.Message);
        }
        finally
        {
            IsActionProgressing = false;
            IsInstalling = false;
            DownloadProgress = 0;
            _installCts?.Dispose();
            _installCts = null;
        }
    }

    private async Task<bool> ShowManualDownloadGuideAsync()
    {
        const string message = "推荐前往使用一键安装自制谱，自动完成所有内容下载，可以直接启动游戏进行游玩，不推荐手动下载melonloader，是否立即前往设置界面？";

        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
            && desktop.MainWindow is MdModManager.Views.MainWindow mainWindow)
        {
            return await mainWindow.ShowConfirmMessageBoxAsync(message, "立即前往", "继续下载");
        }

        return false;
    }

    [RelayCommand]
    private async Task UninstallAsync()
    {
        if (!CanRemove) return;
        IsActionProgressing = true;
        try
        {
            await _melonLoaderService.UninstallAsync();
            RefreshCurrentVersion();
            _notificationService.ShowSuccess(I18nService.Instance["Loader_Removed"]);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Uninstall failed: {ex.Message}");
            _notificationService.ShowFailure(I18nService.Instance["Loader_RemoveError"], ex.Message);
        }
        finally
        {
            IsActionProgressing = false;
        }
    }
}
