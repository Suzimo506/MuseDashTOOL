using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;

namespace MdModManager.ViewModels;

public partial class ChartUploadViewModel : ObservableObject
{
    private readonly IChartPackageProcessor _packageProcessor;
    private readonly IChartUploadService _uploadService;
    private readonly IChartUploadConfigService _uploadConfigService;
    private readonly INotificationService _notificationService;

    private MuseDashAccountInfo? _accountInfo;
    private ChartUploadConfig _currentConfig = ChartUploadConfig.CreateDefault();

    public ObservableCollection<ChartUploadQueueItem> UploadItems { get; } = new();

    [ObservableProperty]
    private string _uploadStatus = I18nService.Instance["Upload_Empty"];

    [ObservableProperty]
    private string _accountSummary = I18nService.Instance["Upload_Account"];

    [ObservableProperty]
    private string _configNotice = string.Empty;

    [ObservableProperty]
    private string _burl = string.Empty;



    public bool CanEditQueue => !IsBusy;
    public string UploadButtonText => IsBusy ? I18nService.Instance["Upload_Progress"] : I18nService.Instance["Upload_Start"];

    public string DropZoneTitle
    {
        get
        {
            var item = UploadItems.FirstOrDefault();
            return item != null
                ? string.Format(I18nService.Instance["Upload_Selected"], item.Title, item.Artist)
                : I18nService.Instance["Upload_Drop"];
        }
    }

    public ChartUploadViewModel(
        IChartPackageProcessor packageProcessor,
        IChartUploadService uploadService,
        IChartUploadConfigService uploadConfigService,
        INotificationService notificationService)
    {
        _packageProcessor = packageProcessor;
        _uploadService = uploadService;
        _uploadConfigService = uploadConfigService;
        _notificationService = notificationService;

        UploadItems.CollectionChanged += OnUploadItemsCollectionChanged;
    }

    public async Task InitializeAsync(CancellationToken token = default)
    {
        await LoadUploadConfigAsync(token);
        await LoadAccountAsync();
    }

    public async Task AddFilesAsync(IEnumerable<string> filePaths)
    {
        var normalizedPaths = filePaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path.Trim())
            .Where(path => path.EndsWith(".mdm", StringComparison.OrdinalIgnoreCase) ||
                           path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (normalizedPaths.Count == 0)
            return;

        // 一次仅允许上传一个文件
        if (normalizedPaths.Count > 1)
        {
            normalizedPaths = normalizedPaths.Take(1).ToList();
        }

        var added = 0;
        foreach (var filePath in normalizedPaths)
        {
            if (UploadItems.Any(item => string.Equals(item.FilePath, filePath, StringComparison.OrdinalIgnoreCase)))
                continue;

            try
            {
                var fileInfo = new System.IO.FileInfo(filePath);
                const long maxSize = 100L * 1024 * 1024; // 100MB
                if (fileInfo.Exists && fileInfo.Length > maxSize)
                {
                    var sizeMb = fileInfo.Length / (1024.0 * 1024.0);
                    _notificationService.ShowFailure(I18nService.Instance["Upload_Size"], string.Format(I18nService.Instance["Upload_TooLarge"], sizeMb));
                    continue;
                }

                var prepared = await _packageProcessor.PrepareUploadAsync(filePath);
                
                // 更换新文件时自动清空之前的（既然一次仅允许上传一个）
                UploadItems.Clear();
                
                UploadItems.Add(new ChartUploadQueueItem
                {
                    Package = prepared,
                    StatusText = I18nService.Instance["Upload_Waiting"]
                });
                added++;
            }
            catch (Exception)
            {
                _notificationService.ShowFailure(I18nService.Instance["Upload_Parse"], I18nService.Instance["Upload_Invalid"]);
            }
        }

        if (added > 0)
        {
            UploadStatus = string.Format(I18nService.Instance["Upload_Added"], added);
            _notificationService.ShowInfo(string.Format(I18nService.Instance["Upload_Count"], added));
        }
        else if (normalizedPaths.Count > 0)
        {
            UploadStatus = I18nService.Instance["Upload_NoMore"];
        }
    }

    [RelayCommand]
    private void RemoveItem(ChartUploadQueueItem? item)
    {
        if (item == null || IsBusy)
            return;

        UploadItems.Remove(item);
        UploadStatus = UploadItems.Count == 0 ? I18nService.Instance["Upload_Empty"] : string.Format(I18nService.Instance["Upload_Left"], UploadItems.Count);
    }

    [RelayCommand]
    private void ClearQueue()
    {
        if (IsBusy)
            return;

        UploadItems.Clear();
        UploadStatus = I18nService.Instance["Upload_Cleared"];
    }

    [RelayCommand]
    private async Task UploadAllAsync()
    {
        if (!CanUpload || _accountInfo == null)
            return;

        IsBusy = true;
        var successCount = 0;
        var failureCount = 0;
        var itemsToUpload = UploadItems.Where(item => !item.IsUploaded).ToList();

        try
        {
            for (var index = 0; index < itemsToUpload.Count; index++)
            {
                var item = itemsToUpload[index];
                item.StatusText = string.Format(I18nService.Instance["Upload_Current"], index + 1, itemsToUpload.Count);
                UploadStatus = string.Format(I18nService.Instance["Upload_Status"], item.Title, index + 1, itemsToUpload.Count);

                var progressIndicator = new Progress<double>(p => 
                {
                    UploadProgress = p;
                });

                var result = await _uploadService.UploadAsync(
                    item.Package,
                    _accountInfo,
                    Burl,
                    progressIndicator);

                if (result.Success)
                {
                    item.IsUploaded = true;
                    item.StatusText = string.IsNullOrWhiteSpace(result.UploadId)
                        ? I18nService.Instance["Upload_Success"]
                        : string.Format(I18nService.Instance["Upload_Id"], result.UploadId);
                    successCount++;
                }
                else
                {
                    item.IsUploaded = false;
                    item.StatusText = string.Format(I18nService.Instance["Upload_Error"], result.Message);
                    failureCount++;
                }
            }

            UploadStatus = failureCount == 0
                ? string.Format(I18nService.Instance["Upload_All"], successCount)
                : string.Format(I18nService.Instance["Upload_Result"], successCount, failureCount);

            if (failureCount == 0)
                _notificationService.ShowSuccess(string.Format(I18nService.Instance["Upload_Finished"], successCount));
            else
                _notificationService.ShowInfo(string.Format(I18nService.Instance["Upload_Mixed"], successCount, failureCount), 2500);
        }
        finally
        {
            IsBusy = false;
            UploadProgress = 0;
        }
    }

    private async Task LoadUploadConfigAsync(CancellationToken token)
    {
        _currentConfig = await _uploadConfigService.GetConfigAsync(token);


        // ConfigNotice moved to LoadAccountAsync
        IsUploadEnabled = _currentConfig.Enabled && _currentConfig.GetApiCandidates().Count > 0;

        if (!IsUploadEnabled)
        {
            UploadStatus = I18nService.Instance["Upload_Offline"];
        }
    }

    private async Task LoadAccountAsync()
    {
        _accountInfo = MuseDashAccountService.CachedAccountInfo
            ?? await Task.Run(MuseDashAccountService.ReadAccountInfo);

        if (_accountInfo == null || string.IsNullOrWhiteSpace(_accountInfo.Uid))
        {
            IsLoggedIn = false;
            AccountSummary = I18nService.Instance["Upload_Login"];
            return;
        }

        var profile = MuseDashAccountService.CachedProfile;
        string displayName;

        if (profile != null && !string.IsNullOrWhiteSpace(profile.Nickname))
        {
            displayName = profile.Nickname;
        }
        else
        {
            displayName = _accountInfo.Nickname ?? _accountInfo.Username ?? _accountInfo.Uid ?? I18nService.Instance["Upload_Player"];
        }

        AccountSummary = displayName;
        ConfigNotice = $"UID: {_accountInfo.Uid}";
        IsLoggedIn = true;
    }

    private void OnUploadItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems != null)
        {
            foreach (var item in e.NewItems.OfType<ChartUploadQueueItem>())
                item.PropertyChanged += OnQueueItemPropertyChanged;
        }

        if (e.OldItems != null)
        {
            foreach (var item in e.OldItems.OfType<ChartUploadQueueItem>())
                item.PropertyChanged -= OnQueueItemPropertyChanged;
        }

        OnPropertyChanged(nameof(CanUpload));
        OnPropertyChanged(nameof(DropZoneTitle));
    }

    private void OnQueueItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChartUploadQueueItem.IsUploaded))
            OnPropertyChanged(nameof(CanUpload));
    }

    [ObservableProperty]
    private bool _isUploadEnabled;

    [ObservableProperty]
    private bool _isLoggedIn;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditQueue))]
    [NotifyPropertyChangedFor(nameof(UploadButtonText))]
    private bool _isBusy;

    [ObservableProperty]
    private double _uploadProgress;

    public bool CanUpload => !IsBusy &&
                             IsUploadEnabled &&
                             IsLoggedIn &&
                             UploadItems.Any(item => !item.IsUploaded);

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanUpload));
    }

    partial void OnIsUploadEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(CanUpload));
    }

    partial void OnIsLoggedInChanged(bool value)
    {
        OnPropertyChanged(nameof(CanUpload));
    }
}
