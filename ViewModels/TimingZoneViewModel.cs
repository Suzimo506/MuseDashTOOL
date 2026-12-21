using System.Diagnostics;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;
using MdModManager.Views;

namespace MdModManager.ViewModels;

public sealed partial class TimingZoneViewModel(
    IConfigService config,
    INotificationService notifications,
    IDownloadManagerService downloads,
    ChartDownloadViewModel player) : ObservableObject
{
    private CancellationToken _pageToken;
    private CancellationTokenSource? _request;
    private string _query = "";
    public bool EnableMarquee => config.Config.EnableChartNameMarquee;
    public string AccountLabel => TimingUploadPage.AccountName ?? "未登录";
    public bool IsSignedIn => TimingUploadPage.AccountName != null;
    private void OnAccountChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        OnPropertyChanged(nameof(AccountLabel));
        OnPropertyChanged(nameof(IsSignedIn));
    });

    [RelayCommand]
    private async Task LogoutAsync()
    {
        try
        {
            await TimingUploadPage.LogoutAsync();
            notifications.ShowSuccess("已退出喵斯兔账号");
        }
        catch (InvalidOperationException e) when (IsSignedIn) { notifications.ShowFailure("暂时无法退出", e.Message); }
        catch (Exception) { notifications.ShowFailure("本机已退出", "未能确认远端退出，服务端会话将自动过期"); }
    }

    [RelayCommand(CanExecute = nameof(TransfersEnabled), AllowConcurrentExecutions = true)]
    private Task PreviewAsync(TimingZoneChart chart) => player.TogglePreviewCommand.ExecuteAsync(chart);

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _hint = "";
    [ObservableProperty] private string _status = "正在连接专区…";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(OpenTimingUploadCommand))]
    private bool _uploadEnabled;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(DownloadChartCommand), nameof(WithdrawCommand), nameof(PreviewCommand))]
    private bool _transfersEnabled;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private IList<TimingZoneChart> _charts = [];
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(PreviousCommand), nameof(NextCommand), nameof(FirstCommand), nameof(LastCommand))]
    private int _page = 1;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(LastCommand))]
    private int _totalPages = 1;

    public Task InitializeAsync(CancellationToken ct)
    {
        TimingUploadPage.Uploaded -= OnUploaded;
        TimingUploadPage.Uploaded += OnUploaded;
        TimingUploadPage.AccountChanged -= OnAccountChanged;
        TimingUploadPage.AccountChanged += OnAccountChanged;
        OnPropertyChanged(nameof(AccountLabel));
        OnPropertyChanged(nameof(IsSignedIn));
        _pageToken = ct;
        SearchText = _query;
        return LoadAsync(Page, _query);
    }

    private void OnUploaded() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        SearchText = _query = "";
        Page = 1;
        if (!_pageToken.IsCancellationRequested)
            _ = LoadAsync(1, "");
    });

    [RelayCommand(CanExecute = nameof(TransfersEnabled))]
    private async Task WithdrawAsync(TimingZoneChart chart)
    {
        if (!chart.IsOwnUpload || (Avalonia.Application.Current?.ApplicationLifetime as
                IClassicDesktopStyleApplicationLifetime)?.MainWindow is not MainWindow window)
            return;
        if (!await window.ShowConfirmMessageBoxAsync($"删除《{chart.Title}》？下架后其他人将无法下载，已下载的本地文件不受影响。"))
            return;
        try
        {
            await TimingZoneService.WithdrawAsync(chart);
            notifications.ShowSuccess("谱面已下架，下载已关闭");
            if (!_pageToken.IsCancellationRequested) await RefreshAsync();
        }
        catch (Exception e) { notifications.ShowFailure("删除失败", e.Message); }
    }

    [RelayCommand]
    private Task SearchAsync() => LoadAsync(1, SearchText?.Trim() ?? "");

    [RelayCommand]
    private Task ClearSearchAsync()
    {
        SearchText = "";
        return LoadAsync(1, "");
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync(Page, _query);

    private bool CanGoBack => Page > 1;
    private bool CanGoForward => Page < TotalPages;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private Task FirstAsync() => LoadAsync(1, _query);

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private Task LastAsync() => LoadAsync(TotalPages, _query);

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private Task PreviousAsync() => LoadAsync(Page - 1, _query);

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private Task NextAsync() => LoadAsync(Page + 1, _query);

    private async Task LoadAsync(int page, string query)
    {
        player.StopPlayback();
        _request?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_pageToken);
        _request = request;
        IsLoading = true;
        Message = "正在加载谱面…";
        Hint = "";
        Charts = [];
        try
        {
            var result = await TimingZoneService.FetchAsync(page, query, request.Token);
            if (page > result.totalPages)
            {
                page = result.totalPages;
                result = await TimingZoneService.FetchAsync(page, query, request.Token);
            }
            request.Token.ThrowIfCancellationRequested();
            _query = query;
            Page = page;
            TotalPages = result.totalPages;
            TransfersEnabled = result.transfersEnabled;
            UploadEnabled = TransfersEnabled && result.uploadEnabled;
            Status = UploadEnabled ? "上传需要登录喵斯兔账号，下载无需登录，暂时有下载次数限制"
                : TransfersEnabled ? "上传暂未开放，下载无需登录，暂时有下载次数限制"
                : "当前仅开放浏览 · 上传与下载暂未开放";
            Charts = result.charts;
            Message = Charts.Count > 0 ? "" : query.Length > 0
                ? "没有找到匹配的谱面，请尝试其他关键词"
                : "暂无谱面";
            if (Charts.Count == 0 && query.Length == 0)
                Hint = UploadEnabled ? "点击右上角上传您的第一张谱面" : "新谱面上架后会显示在这里";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (!request.IsCancellationRequested)
            {
                UploadEnabled = TransfersEnabled = false;
                Status = "暂时无法连接专区";
                Message = e is InvalidOperationException ? e.Message : "谱面加载失败，请稍后刷新重试";
            }
        }
        finally
        {
            if (_request == request)
            {
                _request = null;
                IsLoading = false;
            }
        }
    }

    [RelayCommand(CanExecute = nameof(UploadEnabled))]
    private void OpenTimingUpload()
    {
        try
        {
            var page = TimingUploadPage.Open();
            Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
        }
        catch (Exception e) { notifications.ShowFailure("无法打开上传页", e.Message); }
    }

    [RelayCommand(CanExecute = nameof(TransfersEnabled))]
    private async Task DownloadChartAsync(TimingZoneChart chart)
    {
        var ct = _pageToken;
        var window = (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as MainWindow;
        try
        {
            if (config.Config.EnableDownloadDuplicateCheck)
            {
                var copy = await ChartDuplicateService.FindZoneCopyAsync(config.Config.GamePath, chart, ct);
                ct.ThrowIfCancellationRequested();
                if (copy != null && (window == null ||
                    !await new DuplicateChartDialog(chart, copy).ShowDialog<bool>(window)))
                    return;
            }
            ct.ThrowIfCancellationRequested();
            await TimingZoneService.VerifyAsync();
            ct.ThrowIfCancellationRequested();
            downloads.EnqueueDownload(chart);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (window != null) await window.ShowMessageBoxAsync(e.Message);
            else notifications.ShowFailure("专区验证失败", e.Message);
        }
    }
}
