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
    IChartIndexService index) : ObservableObject
{
    private CancellationToken _pageToken;
    private CancellationTokenSource? _request;
    private string _query = "";
    public bool EnableMarquee => config.Config.EnableChartNameMarquee;

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _hint = "";
    [ObservableProperty] private string _status = "正在连接专区…";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(OpenTimingUploadCommand))]
    private bool _uploadEnabled;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(DownloadChartCommand), nameof(WithdrawCommand))]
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
            Status = UploadEnabled ? "上传需邮箱登录 · 下载自动验证游戏账号和设备"
                : TransfersEnabled ? "下载自动验证游戏账号和设备 · 上传暂未开放"
                : "当前仅开放浏览 · 上传与下载暂未开放";
            Charts = result.charts;
            Message = Charts.Count > 0 ? "" : query.Length > 0
                ? "没有找到匹配的谱面，请尝试其他关键词"
                : "暂无 Timing 谱面";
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
        var window = (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as MainWindow;
        try
        {
            if (config.Config.EnableDownloadDuplicateCheck && index.FindDuplicatesByTitle(chart.Title).Count > 0 &&
                (window == null || !await window.ShowConfirmMessageBoxAsync("已存在同名谱面，仍要下载并保留两份吗？")))
                return;
            await TimingZoneService.VerifyAsync();
            downloads.EnqueueDownload(chart);
        }
        catch (Exception e)
        {
            if (window != null) await window.ShowMessageBoxAsync(e.Message);
            else notifications.ShowFailure("专区验证失败", e.Message);
        }
    }
}
