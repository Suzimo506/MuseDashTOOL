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
    public string AccountLabel => TimingUploadPage.AccountName ?? I18nService.Instance["Zone_SignedOut"];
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
            notifications.ShowSuccess(I18nService.Instance["Zone_LoggedOut"]);
        }
        catch (InvalidOperationException e) when (IsSignedIn) { notifications.ShowFailure(I18nService.Instance["Zone_FailedLogout"], e.Message); }
        catch (Exception) { notifications.ShowFailure(I18nService.Instance["Zone_LocalLogout"], I18nService.Instance["Zone_RemoteLogout"]); }
    }

    [RelayCommand(CanExecute = nameof(TransfersEnabled), AllowConcurrentExecutions = true)]
    private Task PreviewAsync(TimingZoneChart chart) => player.TogglePreviewCommand.ExecuteAsync(chart);

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _hint = "";
    [ObservableProperty] private string _status = I18nService.Instance["Zone_Connecting"];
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
        if (!await window.ShowConfirmMessageBoxAsync(string.Format(I18nService.Instance["Zone_AskRemove"], chart.Title)))
            return;
        try
        {
            await TimingZoneService.WithdrawAsync(chart);
            notifications.ShowSuccess(I18nService.Instance["Zone_Removed"]);
            if (!_pageToken.IsCancellationRequested) await RefreshAsync();
        }
        catch (Exception e) { notifications.ShowFailure(I18nService.Instance["Zone_DeleteFailed"], e.Message); }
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
        Message = I18nService.Instance["Zone_Loading"];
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
            Status = UploadEnabled ? I18nService.Instance["Zone_Status"]
                : TransfersEnabled ? I18nService.Instance["Zone_OnlyDownload"]
                : I18nService.Instance["Zone_ViewOnly"];
            Charts = result.charts;
            Message = Charts.Count > 0 ? "" : query.Length > 0
                ? I18nService.Instance["Zone_NoMatch"]
                : I18nService.Instance["Zone_Empty"];
            if (Charts.Count == 0 && query.Length == 0)
                Hint = UploadEnabled ? I18nService.Instance["Zone_First"] : I18nService.Instance["Zone_Coming"];
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (!request.IsCancellationRequested)
            {
                UploadEnabled = TransfersEnabled = false;
                Status = I18nService.Instance["Zone_Offline"];
                Message = e is InvalidOperationException ? e.Message : I18nService.Instance["Zone_FailedLoad"];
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
        catch (Exception e) { notifications.ShowFailure(I18nService.Instance["Zone_OpenFailed"], e.Message); }
    }

    [RelayCommand(CanExecute = nameof(TransfersEnabled))]
    private async Task DownloadChartAsync(TimingZoneChart chart)
    {
        var ct = _pageToken;
        var window = (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as MainWindow;
        try
        {
            await downloads.EnqueueDownloadAsync(chart, ct: ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (window != null) await window.ShowMessageBoxAsync(e.Message);
            else notifications.ShowFailure(I18nService.Instance["Zone_AuthFailed"], e.Message);
        }
    }
}
