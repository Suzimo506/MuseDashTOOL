using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;
using System.IO.Compression;
using System.Text.Json;
using NAudio.Vorbis;
using NAudio.Wave;
using MdModManager.Views;

namespace MdModManager.ViewModels;

public partial class ChartManagerViewModel : ObservableObject, IDisposable
{
    private readonly IChartService _chartService;
    private readonly IConfigService _configService;
    private readonly IDownloadManagerService _downloadManagerService;
    private const int PageSize = 12;
    public const string RootCategoryKey = "Root_Uncategorized";

    private static readonly SemaphoreSlim _coverSemaphore = new(7);
    private int _currentLoadId = 0;

    // 检查游戏是否运行
    private static bool IsGameRunning()
    {
        try
        {
            return System.Diagnostics.Process.GetProcessesByName("MuseDash")
                .Any(p => !p.HasExited && p.Id != Environment.ProcessId);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>全量谱面列表（原始数据）</summary>
    private ObservableCollection<ChartInfo> _allCharts = new();
    private readonly List<ChartInfo> _filteredCharts = new();
    private bool _deferFiltering;

    /// <summary>搜索过滤后展示的列表</summary>
    public ObservableCollection<ChartInfo> Charts { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadNext))]
    [NotifyPropertyChangedFor(nameof(CanLoadPrev))]
    [NotifyCanExecuteChangedFor(nameof(MigrateLooseChartsCommand))]
    private bool _isLoading;

    [ObservableProperty]
    private string _statusMessage = I18nService.Instance["Charts_Ready"];

    [ObservableProperty]
    private bool _isCustomAlbumsMissing = false;

    [ObservableProperty]
    private bool _isEmpty = true;

    [ObservableProperty]
    private bool _hasNoSearchResults;

    [ObservableProperty]
    private bool _hasVisibleCharts;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(FilterLabel))]
    private ZoneFilter _filter = ZoneFilter.Empty;
    public string FilterLabel => I18nService.Instance[Filter.Active ? "Zone_Filtered" : "Zone_Filter"];

    partial void OnFilterChanged(ZoneFilter value)
    {
        CurrentPage = 1;
        ApplyFilter();
    }

    [RelayCommand] private void ResetFilters() => Filter = ZoneFilter.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadNext))]
    [NotifyPropertyChangedFor(nameof(CanLoadPrev))]
    private int _currentPage = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadNext))]
    [NotifyPropertyChangedFor(nameof(CanLoadPrev))]
    [NotifyPropertyChangedFor(nameof(ShowPageBar))]
    private int _totalPages = 1;
    public bool ShowPageBar => TotalPages > 1;

    [ObservableProperty]
    private double? _requestedScrollY;

    // 批量操作模式
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NotIsBatchMode))]
    private bool _isBatchMode;

    public bool NotIsBatchMode => !IsBatchMode;

    [ObservableProperty]
    private bool _hasChartEditor;

    [RelayCommand]
    private void OpenInMdt(ChartInfo chart)
    {
        if (IsBatchMode) return;
        var editor = ChartEditorLauncher.Find();
        HasChartEditor = editor != null;
        if (editor == null) return;
        try
        {
            ChartEditorLauncher.Open(editor, chart.FilePath);
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("ChartEditor", ex.Message);
            StatusMessage = I18nService.Instance["Charts_MdtFailed"];
        }
    }

    // 当前选中数量
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SelectionLabel))]
    private int _selectedCount;
    public string SelectionLabel => $"{I18nService.Instance["Str_351"]} {SelectedCount}";

    // 当前页是否全选
    [ObservableProperty]
    private bool _isAllSelected;

    // 是否打开移动分类面板
    [ObservableProperty]
    private bool _isMovePanelOpen;


    // 是否打开分类管理面板
    [ObservableProperty]
    private bool _isCategoryManagerPanelOpen;

    [ObservableProperty]
    private bool _isCategoryDeleteMode;

    [ObservableProperty]
    private string _categoryQuery = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoCategoryMatches))]
    private IReadOnlyList<CategoryItem> _visibleCategories = [];

    public bool HasNoCategoryMatches => VisibleCategories.Count == 0;
    public bool HasManageableCategories => CategoryItems.Any(c => c.CanManage);

    partial void OnCategoryQueryChanged(string value) => FilterCategories();
    partial void OnIsCategoryDeleteModeChanged(bool value) => FilterCategories();

    [RelayCommand]
    private void FilterCategories()
    {
        var query = CategoryQuery?.Trim() ?? "";
        VisibleCategories = CategoryItems.Where(c => IsCategoryDeleteMode
            ? c.CanManage
            : c.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void UpdateCategoryCounts()
    {
        var counts = _allCharts.CountBy(c => Path.GetFileName(Path.GetDirectoryName(c.FilePath)) ?? "",
            StringComparer.OrdinalIgnoreCase).ToDictionary(StringComparer.OrdinalIgnoreCase);
        foreach (var category in CategoryItems)
            category.ChartCount = category.IsGlobal ? _allCharts.Count
                : counts.GetValueOrDefault(category.Name == RootCategoryKey ? "Custom_Albums" : category.Name);
    }

    // 当前准备移动的谱面
    [ObservableProperty]
    private ChartInfo? _currentMovingChart;

    [ObservableProperty]
    private ObservableCollection<string> _categories = new() { "全部", RootCategoryKey };

    // 可用于移动的目标分类列表
    public IEnumerable<MoveCategoryItem> MoveCategories
    {
        get
        {
            var list = new List<MoveCategoryItem>
            {
                new MoveCategoryItem { IsCreateNew = true }
            };

            var targetCategories = Categories.Where(c => c != "全部");

            list.AddRange(targetCategories.Select(c => new MoveCategoryItem { Name = c, IsCreateNew = false }));
            return list;
        }
    }



    // 分类包装项列表用于管理界面展示
    public ObservableCollection<CategoryItem> CategoryItems { get; } = new();


    // 勾选待删除分类的计数
    public int SelectedCategoriesForDeletionCount => CategoryItems.Count(c => c.IsSelectedForDeletion && c.CanManage);

    // 是否有选中的分类准备被删除
    public string DeleteCategoriesLabel => string.Format(I18nService.Instance["Batch_DeleteGroups"], SelectedCategoriesForDeletionCount);
    public bool HasSelectedCategoriesForDeletion => SelectedCategoriesForDeletionCount > 0;

    [ObservableProperty]
    private ObservableCollection<string> _sortOptions = new()
    {
        Services.I18nService.Instance["Str_343"] ?? "按名称排序",
        Services.I18nService.Instance["Str_352"] ?? "按分类排序",
        Services.I18nService.Instance["Str_402"] ?? "难度从高到低",
        Services.I18nService.Instance["Str_403"] ?? "难度从低到高"
    };

    [ObservableProperty]
    private int _selectedSortIndex = 0;

    partial void OnSelectedSortIndexChanged(int value)
    {
        if (_isUpdatingSortOptions || value < 0) return;
        CurrentPage = 1;
        ApplyFilter();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCategorySelected))]
    [NotifyPropertyChangedFor(nameof(SelectedCategoryDisplay))]
    private string _selectedCategory = "全部";

    // 选中可管理分类
    public bool IsCategorySelected => CanManageCategoryName(SelectedCategory);


    public string SelectedCategoryDisplay => string.IsNullOrEmpty(SelectedCategory) || SelectedCategory == "全部"
        ? I18nService.Instance["Str_389"] : GetCategoryDisplayName(SelectedCategory);

    partial void OnSelectedCategoryChanged(string value)
    {
        if (string.IsNullOrEmpty(value)) return;

        CurrentPage = 1;
        ApplyFilter();

        // 更新分类项激活状态
        foreach (var item in CategoryItems)
        {
            item.IsActive = (item.Name == value);
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        CurrentPage = 1;
        ApplyFilter();
    }


    public bool EnableMarquee => _configService.Config.EnableChartNameMarquee;

    public bool CanLoadNext => CurrentPage < TotalPages && !IsLoading;
    public bool CanLoadPrev => CurrentPage > 1 && !IsLoading;

    // Audio playback
    private WaveOutEvent? _waveOut;
    private ChartInfo? _playingChart;
    private CancellationTokenSource? _stopCts;

    private readonly IChartIndexService _chartIndexService;

    [ObservableProperty]
    private bool _isToolboxPanelOpen;

    [ObservableProperty]
    private bool _isToolboxMinimized = false;

    [ObservableProperty]
    private bool _isDeduplicationRunning;

    [ObservableProperty]
    private bool _isShowingDeduplication;

    public ObservableCollection<DuplicateCheckItem> LocalDuplicatesList { get; } = new();

    [ObservableProperty] private IReadOnlyList<DuplicateGroupItem> _duplicateGroups = [];
    private int _scanVersion;
    private CancellationTokenSource? _duplicateScan;


    // 工具箱底部状态信息仅显示总数
    public string ToolboxStatusString
    {
        get
        {
            bool isEn = Services.I18nService.Instance.CurrentLanguage == "en-US";
            return isEn ? $"Total {_allCharts.Count} charts" : $"共 {_allCharts.Count} 张谱面";
        }
    }

    public ChartManagerViewModel(
        IChartService chartService, 
        IConfigService configService, 
        IDownloadManagerService downloadManagerService,
        IChartIndexService chartIndexService)
    {
        _chartService = chartService;
        _configService = configService;
        _downloadManagerService = downloadManagerService;
        _chartIndexService = chartIndexService;

        // 订阅语言变更更新排序选项与重新加载文字
        I18nService.Instance.PropertyChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(FilterLabel));
        OnPropertyChanged(nameof(SelectionLabel));
        UpdateSortOptions();
        OnPropertyChanged(nameof(MoveCategories));
        OnPropertyChanged(nameof(DeleteCategoriesLabel));
        OnPropertyChanged(nameof(SelectedCategoryDisplay));
        foreach (var item in CategoryItems) item.RefreshLocalizedText();
        FilterCategories();
        ApplyFilter();
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await Views.NoticePanel.TipsAsync(_configService, Views.NoticePanel.Guide.Charts, Views.NoticePanel.Guide.Migration, Views.NoticePanel.Guide.Categories);

        await Task.Run(() => Reload(), ct);
    }

    [RelayCommand]
    private async Task RefreshAsync() => await Task.Run(() => Reload());

    private bool CanMigrateLooseCharts() => !IsLoading;

    [RelayCommand(CanExecute = nameof(CanMigrateLooseCharts))]
    private async Task MigrateLooseChartsAsync()
    {
        var i18n = I18nService.Instance;
        var gamePath = _configService.Config.GamePath;
        if (string.IsNullOrWhiteSpace(gamePath) || !System.IO.Directory.Exists(gamePath))
        {
            StatusMessage = i18n["ChartMigration_InvalidPath"];
            return;
        }

        var window = (Avalonia.Application.Current?.ApplicationLifetime as
            Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;

        StatusMessage = i18n["ChartMigration_Working"];
        CustomChartMigrationResult result;
        try
        {
            result = await CustomChartMigrationService.MigrateLooseChartsAsync(gamePath, IsGameRunning());
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("ChartManager", $"Loose chart scan failed: {ex}");
            StatusMessage = i18n["ChartMigration_ScanFailed"];
            if (window != null)
                await MessageBox.ShowDialogAsync(window, $"{StatusMessage}\n\n{ex.Message}");
            return;
        }

        var summary = result.MigratedChartCount == 0 && result.Errors.Count == 0 && result.DeferredChartCount == 0
            ? i18n["ChartMigration_NoCharts"]
            : string.Format(i18n["ChartMigration_Result"], result.MigratedChartCount, result.Errors.Count);
        if (result.DeferredChartCount > 0)
            summary += " " + string.Format(i18n["ChartMigration_Deferred"], result.DeferredChartCount);

        if (result.MigratedChartCount > 0 && gamePath == _configService.Config.GamePath)
        {
            var page = CurrentPage;
            await Task.Run(() => Reload(page));
        }

        // Reload queues its own status updates. Queue the result after them.
        Avalonia.Threading.Dispatcher.UIThread.Post(() => StatusMessage = summary);
        if (result.Errors.Count > 0)
        {
            foreach (var error in result.Errors)
                RuntimeLog.Write("ChartManager", error);

            if (window != null)
            {
                var details = string.Join("\n", result.Errors.Take(3));
                if (result.Errors.Count > 3)
                    details += "\n" + i18n["ChartMigration_MoreDetails"];
                await MessageBox.ShowDialogAsync(window, $"{summary}\n\n{details}");
            }
        }
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    private void ToggleBatchMode()
    {
        IsBatchMode = !IsBatchMode;
        if (!IsBatchMode)
            ClearAllSelections();
    }

    [RelayCommand]
    private void ToggleSelectChart(ChartInfo chart)
    {
        chart.IsSelected = !chart.IsSelected;
        UpdateSelectedCount();
        UpdateIsAllSelected();
    }

    [RelayCommand]
    private void ToggleSelectAll()
    {
        var targetState = !IsAllSelected;
        foreach (var chart in Charts)
            chart.IsSelected = targetState;
        UpdateSelectedCount();
        UpdateIsAllSelected();
    }

    [RelayCommand]
    private async Task DeleteSelectedCharts()
    {
        var toDelete = _allCharts.Where(c => c.IsSelected).ToList();
        if (toDelete.Count == 0) return;

        // 游戏运行时限制非未分类谱面删除
        if (IsGameRunning() && toDelete.Any(c => System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(c.FilePath)) != "Custom_Albums"))
        {
            var app = Avalonia.Application.Current;
            var mainWindow = (app?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            if (mainWindow != null)
            {
                await MessageBox.ShowDialogAsync(mainWindow, Services.I18nService.Instance["Str_442"]);
            }
            return;
        }

        StopCurrentPlayback();
        foreach (var chart in toDelete)
        {
            try
            {
                _chartIndexService.RemoveFromIndex(chart.FilePath);
                _chartService.DeleteChart(chart);
                chart.CleanupCoverResources();
                _allCharts.Remove(chart);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ChartManager] Batch delete error: {ex.Message}");
            }
        }

        IsBatchMode = false;
        ApplyFilter();
        RefreshDuplicateGroupsIfNecessary();
    }

    private void ClearAllSelections()
    {
        foreach (var chart in _allCharts)
            chart.IsSelected = false;
        SelectedCount = 0;
        IsAllSelected = false;
    }

    private void UpdateSelectedCount()
    {
        SelectedCount = _allCharts.Count(c => c.IsSelected);
    }

    private void UpdateIsAllSelected()
    {
        IsAllSelected = Charts.Count > 0 && Charts.All(c => c.IsSelected);
    }

    private void Reload(int? requestedPage = null)
    {
        StopCurrentPlayback();
        foreach (var existingChart in _allCharts.ToList())
            existingChart.CleanupCoverResources();

        var targetPage = requestedPage.GetValueOrDefault(1);
        var hasEditor = ChartEditorLauncher.Find() != null;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            HasChartEditor = hasEditor;
            GoBackToToolbox();
            DuplicateGroups = [];
            _allCharts.Clear();
            _filteredCharts.Clear();
            Charts.Clear();
            IsEmpty = true;
            HasNoSearchResults = false;
            HasVisibleCharts = false;
            IsCustomAlbumsMissing = false;
            CurrentPage = Math.Max(1, targetPage);
            TotalPages = 1;
            IsBatchMode = false;
            SelectedCount = 0;
            IsAllSelected = false;
            IsLoading = true;
            StatusMessage = Services.I18nService.Instance.CurrentLanguage == "en-US" ? "Loading..." : "正在加载...";
        });

        var gamePath = _configService.Config.GamePath;
        if (string.IsNullOrEmpty(gamePath))
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                IsLoading = false;
                StatusMessage = Services.I18nService.Instance.CurrentLanguage == "en-US"
                    ? "Game path not set, please configure the game directory in settings first"
                    : "游戏路径未设置，请先在设置中配置游戏目录";
            });
            return;
        }

        var albumsDir = System.IO.Path.Combine(gamePath, "Custom_Albums");
        bool isCustomAlbumsMissing = !System.IO.Directory.Exists(albumsDir);
        bool hasCustomAlbums = System.IO.Directory.Exists(albumsDir);

        var categories = new List<string> { "全部" };
        bool hasRootCharts = false;
        if (hasCustomAlbums)
        {
            if (System.IO.Directory.GetFiles(albumsDir, "*.mdm").Length > 0)
            {
                hasRootCharts = true;
            }

            if (hasRootCharts)
            {
                categories.Insert(1, RootCategoryKey);
            }

            foreach (var subDir in System.IO.Directory.GetDirectories(albumsDir))
            {
                var folderName = System.IO.Path.GetFileName(subDir);
                if (System.IO.File.Exists(System.IO.Path.Combine(subDir, "pack.json")))
                {
                    categories.Add(folderName);
                }
            }
        }


        var charts = _chartService.LoadCharts(gamePath, _downloadManagerService.SessionDownloadedFiles)
            .OrderByDescending(chart => chart.IsNewDownload)
            .ThenBy(chart => chart.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(chart => System.IO.Path.GetFileName(chart.FilePath), StringComparer.OrdinalIgnoreCase)
            .ToList();


        categories = categories
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            IsCustomAlbumsMissing = isCustomAlbumsMissing;

            var prevSelected = SelectedCategory;
            if (string.IsNullOrEmpty(prevSelected))
                prevSelected = "全部";

            Categories.Clear();
            CategoryItems.Clear();
            if (!categories.Contains(prevSelected))
                prevSelected = "全部";

            foreach (var cat in categories)
            {
                Categories.Add(cat);
                CategoryItems.Add(new CategoryItem { Name = cat, IsActive = (cat == prevSelected) });
            }

            OnPropertyChanged(nameof(MoveCategories));
            NotifyCategorySelection();

            if (Categories.Contains(prevSelected))
                SelectedCategory = prevSelected;
            else
                SelectedCategory = "全部";

            foreach (var chart in charts)
                _allCharts.Add(chart);

            OnPropertyChanged(nameof(HasManageableCategories));
            if (IsCategoryManagerPanelOpen)
            {
                UpdateCategoryCounts();
                FilterCategories();
            }

            // 构建自制谱内存快速哈希索引结构
            _chartIndexService.IndexAll(_allCharts);

            ApplyFilter();
            OnPropertyChanged(nameof(ToolboxStatusString));
            IsLoading = false;
        });
    }

    internal static bool MatchesFilter(ChartInfo chart, ZoneFilter filter)
    {
        var wanted = filter.Features;
        if ((wanted.HasVideo && !chart.Features.HasVideo) ||
            (wanted.HasTalk && !chart.Features.HasTalk) ||
            (wanted.HasTiming && !chart.Features.HasTiming)) return false;
        if (filter.Scenes.Length > 0 && !chart.Scenes.Any(filter.Scenes.Contains)) return false;
        if (filter.Levels.Length == 0) return true;
        foreach (var label in chart.Difficulties)
        {
            if (string.IsNullOrWhiteSpace(label) || label is "0" or "-" or "—") continue;
            int level = TryParseDifficulty(label, out var n) ? Math.Clamp(n, 0, 12) : 0;
            if (filter.Levels.Contains(level)) return true;
        }
        return false;
    }

    private void ApplyFilter()
    {
        if (_deferFiltering) return;
        var search = SearchText?.Trim();
        _filteredCharts.Clear();

        var enableFuzzy = _configService.Config.EnableFuzzySearch;

        foreach (var chart in _allCharts)
        {

            // 分类过滤
            if (!IsChartInSelectedCategory(chart) || !MatchesFilter(chart, Filter))
                continue;

            // 搜索过滤
            if (string.IsNullOrEmpty(search)
                || MdModManager.Helpers.SearchHelper.IsMatch(chart.Name, search, enableFuzzy)
                || MdModManager.Helpers.SearchHelper.IsMatch(chart.MusicAuthor, search, enableFuzzy)
                || MdModManager.Helpers.SearchHelper.IsMatch(chart.ChartAuthor, search, enableFuzzy))
            {
                _filteredCharts.Add(chart);
            }
        }

        // 按照选定的规则排序数据
        var sorted = _filteredCharts.OrderByDescending(c => c.IsNewDownload);
        IOrderedEnumerable<ChartInfo> finalSorted;
        if (SelectedSortIndex == 1)
        {
            finalSorted = sorted
                .ThenBy(c => c.CategoryName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase);
        }
        else if (SelectedSortIndex == 2)
        {
            finalSorted = sorted
                .ThenByDescending(c => GetMaxDifficulty(c))
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase);
        }
        else if (SelectedSortIndex == 3)
        {
            finalSorted = sorted
                .ThenBy(c => GetMaxDifficulty(c))
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            finalSorted = sorted
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase);
        }

        var sortedList = finalSorted.ToList();
        _filteredCharts.Clear();
        foreach (var c in sortedList)
        {
            _filteredCharts.Add(c);
        }

        TotalPages = Math.Max(1, (int)Math.Ceiling((double)_filteredCharts.Count / PageSize));
        if (CurrentPage > TotalPages)
            CurrentPage = TotalPages;

        RefreshPagedCharts();
        UpdateStateAndStatus();
    }

    private void RefreshPagedCharts()
    {
        var nextCharts = _filteredCharts
                     .Skip((CurrentPage - 1) * PageSize)
                     .Take(PageSize)
                     .ToList();

        foreach (var chart in Charts.ToList())
        {
            if (!nextCharts.Contains(chart))
            {
                chart.CleanupCoverResources();
            }
        }

        Charts.Clear();

        foreach (var chart in nextCharts)
        {
            Charts.Add(chart);
        }

        HasVisibleCharts = Charts.Count > 0;
        RequestedScrollY = 0;
        // 数据刷新后更新全选状态
        UpdateIsAllSelected();

        _ = EnsureCurrentPageCoversLoadedAsync();
    }

    private async Task EnsureCurrentPageCoversLoadedAsync()
    {
        int myId = System.Threading.Interlocked.Increment(ref _currentLoadId);
        var snapshot = Charts.ToList();

        foreach (var chart in snapshot)
        {
            if (myId != _currentLoadId) break;
            if (chart.HasAnyCover) continue;

            await _coverSemaphore.WaitAsync();
            try
            {
                if (myId != _currentLoadId) break;
                if (!chart.HasAnyCover)
                {
                    await _chartService.LoadCoverAsync(chart);
                }
            }
            finally
            {
                _coverSemaphore.Release();
            }
        }
    }

    private void UpdateStateAndStatus()
    {
        IsEmpty = _allCharts.Count == 0;
        HasNoSearchResults = _allCharts.Count > 0 && _filteredCharts.Count == 0;

        if (IsCustomAlbumsMissing)
        {
            StatusMessage = I18nService.Instance["Charts_NeedFolder"];
            return;
        }

        if (IsEmpty)
        {
            StatusMessage = I18nService.Instance["Charts_NoLocal"];
            return;
        }

        if (Filter.Active)
        {
            StatusMessage = string.Format(I18nService.Instance["Str_344"], CurrentPage, TotalPages, _filteredCharts.Count);
            return;
        }
        int categoryTotal = _allCharts.Count(IsChartInSelectedCategory);

        if (SelectedCategory == "全部")
        {
            StatusMessage = string.Format(Services.I18nService.Instance["Str_344"], CurrentPage, TotalPages, _allCharts.Count);
        }
        else
        {
            StatusMessage = string.Format(Services.I18nService.Instance["Str_346"], categoryTotal);
        }
    }


    public static bool CanManageCategoryName(string category)
    {
        return !string.IsNullOrEmpty(category)
            && category != "全部"
            && category != "未分类"
            && category != "Uncategorized"
            && category != RootCategoryKey;
    }



    public static string GetCategoryDisplayName(string category)
    {
        if (category == RootCategoryKey)
            return I18nService.Instance["Str_390"];
        return category;
    }

    private bool IsChartInSelectedCategory(ChartInfo chart)
    {
        if (SelectedCategory == "全部") return true;
        if (SelectedCategory == RootCategoryKey)
        {
            var parentName = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(chart.FilePath));
            return parentName == "Custom_Albums";
        }

        var normalParentName = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(chart.FilePath));
        return normalParentName == SelectedCategory;
    }
    [RelayCommand]
    private void TogglePreview(ChartInfo chart)
    {
        if (_playingChart == chart)
        {
            StopCurrentPlayback();
            return;
        }

        StopCurrentPlayback();
        PlayDemo(chart);
    }

    private void PlayDemo(ChartInfo chart)
    {
        var stream = _chartService.OpenDemoStream(chart);
        if (stream == null)
        {
            // 该谱面文件内没有音频文件
            StatusMessage = string.Format(I18nService.Instance["Charts_NoPreview"], chart.Name);
            return;
        }

        try
        {
            var ext = System.IO.Path.GetExtension(chart.DemoEntryName ?? "").ToLowerInvariant();

            // 根据文件扩展名选择解码器
            IWaveProvider waveProvider;
            if (ext == ".ogg")
            {
                waveProvider = new VorbisWaveReader(stream);
            }
            else if (ext == ".mp3")
            {
                waveProvider = new Mp3FileReader(stream);
            }
            else
            {
                // .wav 或其他由 WaveFileReader 支持的格式
                waveProvider = new WaveFileReader(stream);
            }

            _waveOut = new WaveOutEvent();
            _waveOut.Init(PreviewAudio.WithVolume(waveProvider, _configService.Config.ChartPreviewVolume));

            _stopCts = new CancellationTokenSource();
            var cts = _stopCts;
            var provider = waveProvider; // capture for lambda

            _waveOut.PlaybackStopped += (_, _) =>
            {
                if (!cts.IsCancellationRequested)
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        chart.IsPlaying = false;
                        if (_playingChart == chart) _playingChart = null;
                    });
                }
                if (provider is IDisposable d) d.Dispose();
                stream.Dispose();
            };

            _waveOut.Play();
            _playingChart = chart;
            chart.IsPlaying = true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ChartManager] Playback error: {ex.Message}");
            StatusMessage = string.Format(I18nService.Instance["Charts_PreviewError"], ex.Message);
            stream.Dispose();
        }
    }

    private void StopCurrentPlayback()
    {
        _stopCts?.Cancel();
        _stopCts = null;

        if (_playingChart != null)
        {
            _playingChart.IsPlaying = false;
            _playingChart = null;
        }

        if (_waveOut != null)
        {
            _waveOut.Stop();
            _waveOut.Dispose();
            _waveOut = null;
        }
    }

    [RelayCommand]
    private async Task DeleteChart(ChartInfo chart)
    {
        // 游戏运行时限制非未分类谱面删除
        if (IsGameRunning())
        {
            var parentName = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(chart.FilePath));
            if (parentName != "Custom_Albums")
            {
                var app = Avalonia.Application.Current;
                var mainWindow = (app?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
                if (mainWindow != null)
                {
                    await MessageBox.ShowDialogAsync(mainWindow, Services.I18nService.Instance["Str_442"]);
                }
                return;
            }
        }

        if (_playingChart == chart)
            StopCurrentPlayback();

        try
        {
            _chartIndexService.RemoveFromIndex(chart.FilePath);
            _chartService.DeleteChart(chart);
            chart.CleanupCoverResources();
            _allCharts.Remove(chart);
            ApplyFilter();
            RefreshDuplicateGroupsIfNecessary();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ChartManager] Delete error: {ex.Message}");
        }
    }

    public async Task ImportChartAsync(string sourceFile)
    {
        var gamePath = _configService.Config.GamePath;
        if (string.IsNullOrEmpty(gamePath))
        {
            StatusMessage = Services.I18nService.Instance.CurrentLanguage == "en-US" ? "Game path not set, cannot import" : "游戏路径未设置，无法导入";
            return;
        }

        try
        {
            var targetCategory = GetImportTargetCategory();
            var targetDir = GetTargetFolder(gamePath, targetCategory);
            if (!System.IO.Directory.Exists(targetDir))
                System.IO.Directory.CreateDirectory(targetDir);

            string destFileName = System.IO.Path.GetFileName(sourceFile);
            
            // Handle ZIP conversion
            if (sourceFile.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                // Validate ZIP content
                bool isValidChart = false;
                using (var zip = ZipFile.OpenRead(sourceFile))
                {
                    isValidChart = zip.Entries.Any(e => 
                        e.Name.Equals("info.json", StringComparison.OrdinalIgnoreCase) || 
                        e.Name.Equals("map.json", StringComparison.OrdinalIgnoreCase) ||
                        e.Name.EndsWith(".epk", StringComparison.OrdinalIgnoreCase));
                }

                if (!isValidChart)
                {
                    StatusMessage = I18nService.Instance["Charts_BadImport"];
                    return;
                }

                // Change extension to .mdm
                destFileName = System.IO.Path.GetFileNameWithoutExtension(sourceFile) + ".mdm";
            }

            var destFile = System.IO.Path.Combine(targetDir, destFileName);
            System.IO.File.Copy(sourceFile, destFile, true);
            ChartService.ConvertEpkToInfoJsonInPlace(destFile);
            _downloadManagerService.SessionDownloadedFiles.Add(System.IO.Path.GetFullPath(destFile));

            StatusMessage = string.Format(I18nService.Instance["Charts_Imported"], destFileName);
            Reload();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ChartManager] Import error: {ex.Message}");
            StatusMessage = I18nService.Instance["Charts_ImportFailed"] + ex.Message;
        }
    }

    private string GetImportTargetCategory()
    {

        if (string.IsNullOrWhiteSpace(SelectedCategory) || SelectedCategory == "全部")
            return RootCategoryKey;

        return SelectedCategory;
    }

    public void Dispose()
    {
        ++_scanVersion;
        _duplicateScan?.Cancel();
        I18nService.Instance.PropertyChanged -= OnLanguageChanged;
        StopCurrentPlayback();
        foreach (var c in _allCharts)
            c.CleanupCoverResources();
    }

    [RelayCommand]
    private void LoadFirstPage() => ChangePage(1);

    [RelayCommand]
    private void LoadPrevPage()
    {
        if (CanLoadPrev)
            ChangePage(CurrentPage - 1);
    }

    [RelayCommand]
    private void LoadNextPage()
    {
        if (CanLoadNext)
            ChangePage(CurrentPage + 1);
    }

    [RelayCommand]
    private void LoadLastPage() => ChangePage(TotalPages);

    [RelayCommand]
    private void JumpPage(int page) => ChangePage(page);

    private void ChangePage(int page)
    {
        if (page < 1 || page > TotalPages)
            return;

        CurrentPage = page;
        RefreshPagedCharts();
        UpdateStateAndStatus();
    }

    [RelayCommand]
    private void OpenFolder()
    {
        var gamePath = _configService.Config.GamePath;
        if (string.IsNullOrEmpty(gamePath))
        {
            StatusMessage = Services.I18nService.Instance.CurrentLanguage == "en-US" ? "Open failed: Game path not set" : "打开失败: 游戏路径未设置";
            return;
        }

        var customAlbumsPath = System.IO.Path.Combine(gamePath, "Custom_Albums");
        if (!System.IO.Directory.Exists(customAlbumsPath))
        {
            try
            {
                System.IO.Directory.CreateDirectory(customAlbumsPath);
            }
            catch (Exception ex)
            {
                StatusMessage = string.Format(I18nService.Instance["Charts_FolderFailed"], ex.Message);
                return;
            }
        }

        try
        {
            MdModManager.Helpers.ProcessHelper.OpenFolder(customAlbumsPath);
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(I18nService.Instance["Charts_OpenFailed"], ex.Message);
        }
    }

    [RelayCommand]
    private void OpenCategoryManagerPanel()
    {
        CategoryQuery = "";
        IsCategoryDeleteMode = false;
        UpdateCategoryCounts();
        FilterCategories();
        IsCategoryManagerPanelOpen = true;
    }

    [RelayCommand]
    private void CloseCategoryManagerPanel()
    {
        IsCategoryManagerPanelOpen = false;
        if (IsCategoryDeleteMode) ToggleCategoryDeleteMode();
    }

    private void NotifyCategorySelection()
    {
        OnPropertyChanged(nameof(SelectedCategoriesForDeletionCount));
        OnPropertyChanged(nameof(DeleteCategoriesLabel));
        OnPropertyChanged(nameof(HasSelectedCategoriesForDeletion));
    }

    [RelayCommand]
    private void ToggleCategoryDeleteMode()
    {
        CategoryQuery = "";
        foreach (var item in CategoryItems) item.IsSelectedForDeletion = false;
        IsCategoryDeleteMode = !IsCategoryDeleteMode;
        NotifyCategorySelection();
    }

    [RelayCommand]
    private void SelectAllCategoriesForDeletion()
    {
        foreach (var item in CategoryItems) item.IsSelectedForDeletion = item.CanManage;
        NotifyCategorySelection();
    }

    [RelayCommand]
    private void InvertCategorySelectionForDeletion()
    {
        foreach (var item in CategoryItems.Where(c => c.CanManage))
            item.IsSelectedForDeletion = !item.IsSelectedForDeletion;
        NotifyCategorySelection();
    }

    // 处理分类项被点击逻辑
    [RelayCommand]
    private void OnCategoryItemClick(CategoryItem item)
    {
        if (item == null) return;
        if (IsCategoryDeleteMode)
        {
            if (!item.CanManage) return;
            item.IsSelectedForDeletion = !item.IsSelectedForDeletion;
            NotifyCategorySelection();
        }
        else
        {
            SelectedCategory = item.Name;
            IsCategoryManagerPanelOpen = false;
        }
    }

    // 重命名指定名称的自定义分类
    [RelayCommand]
    private async Task RenameSpecificCategoryAsync(string oldName)
    {
        if (!CanManageCategoryName(oldName)) return;

        // 游戏运行时限制分类重命名
        if (IsGameRunning())
        {
            var curApp = Avalonia.Application.Current;
            var curWindow = (curApp?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            if (curWindow != null)
            {
                await MessageBox.ShowDialogAsync(curWindow, Services.I18nService.Instance["Str_442"]);
            }
            return;
        }

        var gamePath = _configService.Config.GamePath;
        if (string.IsNullOrEmpty(gamePath))
        {
            StatusMessage = Services.I18nService.Instance.CurrentLanguage == "en-US" ? "Game path not set, cannot rename" : "游戏路径未设置，无法重命名";
            return;
        }

        var app = Avalonia.Application.Current;
        var mainWindow = (app?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (mainWindow == null) return;

        var oldDisplayName = GetCategoryDisplayName(oldName);
        var oldInputName = oldName;
        var newName = await InputDialog.ShowDialogAsync(mainWindow, I18nService.Instance["Charts_Rename"], I18nService.Instance["Charts_RenameHint"], oldInputName);
        if (string.IsNullOrWhiteSpace(newName) || newName == oldName)
            return;

        newName = SanitizeCategoryName(newName);
        if (string.IsNullOrWhiteSpace(newName) || newName == oldInputName)
            return;

        var targetCategory = newName;
        var sourceDir = GetTargetFolder(gamePath, oldName);
        var targetDir = GetTargetFolder(gamePath, targetCategory);

        if (System.IO.Directory.Exists(targetDir))
        {
            await MessageBox.ShowDialogAsync(mainWindow, I18nService.Instance["Charts_Exists"]);
            return;
        }

        StopCurrentPlayback();
        foreach (var existingChart in _allCharts)
        {
            existingChart.CleanupCoverResources();
        }

        try
        {
            System.IO.Directory.Move(sourceDir, targetDir);

            {
                var packJsonPath = System.IO.Path.Combine(targetDir, "pack.json");
                if (System.IO.File.Exists(packJsonPath))
                {
                    var packData = new
                    {
                        Title = newName,
                        TitleColorHex = "#ffffff",
                        LongTextScroll = false
                    };
                    var jsonStr = JsonSerializer.Serialize(packData, new JsonSerializerOptions { WriteIndented = true });
                    await System.IO.File.WriteAllTextAsync(packJsonPath, jsonStr, System.Text.Encoding.UTF8);
                }
            }

            StatusMessage = string.Format(I18nService.Instance["Charts_Renamed"], oldDisplayName, GetCategoryDisplayName(targetCategory));
            if (SelectedCategory == oldName)
            {
                SelectedCategory = targetCategory;
            }
            Reload();
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(I18nService.Instance["Charts_RenameError"], ex.Message);
        }
    }

    // 删除指定名称的自定义分类
    [RelayCommand]
    private async Task DeleteSpecificCategoryAsync(string oldName)
    {
        if (!CanManageCategoryName(oldName)) return;

        // 游戏运行时限制分类删除
        if (IsGameRunning())
        {
            var curApp = Avalonia.Application.Current;
            var curWindow = (curApp?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            if (curWindow != null)
            {
                await MessageBox.ShowDialogAsync(curWindow, Services.I18nService.Instance["Str_442"]);
            }
            return;
        }

        var gamePath = _configService.Config.GamePath;
        if (string.IsNullOrEmpty(gamePath))
        {
            StatusMessage = Services.I18nService.Instance.CurrentLanguage == "en-US" ? "Game path not set, cannot delete" : "游戏路径未设置，无法删除";
            return;
        }

        var app = Avalonia.Application.Current;
        var mainWindow = (app?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (mainWindow == null) return;

        var oldDisplayName = GetCategoryDisplayName(oldName);
        var confirmMsg = Services.I18nService.Instance.CurrentLanguage == "en-US"
            ? $"Are you sure you want to delete the category \"{oldDisplayName}\"?\nDeleting this category will move all of its charts back to \"Uncategorized\"."
            : $"确定要删除分类《{oldDisplayName}》吗？\n删除分类将把其中的所有谱面文件移回未分类。";
        var confirmed = await MessageBox.ShowDialogAsync(mainWindow, confirmMsg, true);
        if (!confirmed) return;

        StopCurrentPlayback();
        foreach (var existingChart in _allCharts)
        {
            existingChart.CleanupCoverResources();
        }

        try
        {
            var rootDir = System.IO.Path.Combine(gamePath, "Custom_Albums");
            var sourceDir = GetTargetFolder(gamePath, oldName);

            if (System.IO.Directory.Exists(sourceDir))
            {
                var searchOption = System.IO.SearchOption.TopDirectoryOnly;
                foreach (var file in System.IO.Directory.GetFiles(sourceDir, "*.mdm", searchOption))
                {
                    var destFile = GetAvailableChartPath(rootDir, System.IO.Path.GetFileName(file));


                    System.IO.File.Move(file, destFile);
                }

                System.IO.Directory.Delete(sourceDir, true);
            }


            StatusMessage = string.Format(I18nService.Instance["Charts_Deleted"], oldDisplayName);
            if (SelectedCategory == oldName)
            {
                SelectedCategory = "全部";
            }
            Reload();
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(I18nService.Instance["Charts_DeleteError"], ex.Message);
        }
    }

    [RelayCommand]
    private async Task CleanUpBrokenChartsAsync()
    {
        var app = Avalonia.Application.Current;
        var mainWindow = (app?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (mainWindow == null) return;

        var brokenCharts = _chartService.BrokenCharts;
        if (brokenCharts == null || brokenCharts.Count == 0)
        {
            await MessageBox.ShowDialogAsync(mainWindow, MdModManager.Services.I18nService.Instance["Str_408"] ?? "没有发现损坏的谱面文件。");
            return;
        }

        string fileList = string.Join("\n", brokenCharts.Select(System.IO.Path.GetFileName));
        if (brokenCharts.Count > 10)
        {
            string moreText = MdModManager.Services.I18nService.Instance.CurrentLanguage == "zh-CN" ? $"\n...等共 {brokenCharts.Count} 个文件" : $"\n...and others ({brokenCharts.Count} in total)";
            fileList = string.Join("\n", brokenCharts.Take(10).Select(System.IO.Path.GetFileName)) + moreText;
        }

        string template = MdModManager.Services.I18nService.Instance["Str_409"] ?? "发现 {0} 个无法识别的损坏谱面文件，是否确认删除？\n\n{1}";
        var confirmed = await MessageBox.ShowDialogAsync(mainWindow, string.Format(template, brokenCharts.Count, fileList), true);
        if (!confirmed) return;

        int deletedCount = 0;
        foreach (var file in brokenCharts)
        {
            try
            {
                if (System.IO.File.Exists(file))
                {
                    System.IO.File.Delete(file);
                    deletedCount++;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ChartManager] Failed to delete broken chart {file}: {ex.Message}");
            }
        }

        string successTemplate = MdModManager.Services.I18nService.Instance["Str_410"] ?? "成功清理了 {0} 个损坏的谱面文件。";
        StatusMessage = string.Format(successTemplate, deletedCount);
        Reload();
    }



    private static string GetAvailableChartPath(string destinationDir, string fileName)
    {
        var candidate = System.IO.Path.Combine(destinationDir, fileName);
        if (!System.IO.File.Exists(candidate))
            return candidate;

        var name = System.IO.Path.GetFileNameWithoutExtension(fileName);
        var extension = System.IO.Path.GetExtension(fileName);
        for (var i = 1; ; i++)
        {
            candidate = System.IO.Path.Combine(destinationDir, $"{name}_{i}{extension}");
            if (!System.IO.File.Exists(candidate))
                return candidate;
        }
    }


    // 批量删除所有勾选的分类
    [RelayCommand]
    private async Task DeleteSelectedCategoriesAsync()
    {
        var toDelete = CategoryItems.Where(c => c.IsSelectedForDeletion && c.CanManage).Select(c => c.Name).ToList();
        if (toDelete.Count == 0) return;

        // 游戏运行时限制批量删除分类
        if (IsGameRunning())
        {
            var curApp = Avalonia.Application.Current;
            var curWindow = (curApp?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            if (curWindow != null)
            {
                await MessageBox.ShowDialogAsync(curWindow, Services.I18nService.Instance["Str_442"]);
            }
            return;
        }

        var gamePath = _configService.Config.GamePath;
        if (string.IsNullOrEmpty(gamePath))
        {
            StatusMessage = Services.I18nService.Instance.CurrentLanguage == "en-US" ? "Game path not set, cannot delete" : "游戏路径未设置，无法删除";
            return;
        }

        var app = Avalonia.Application.Current;
        var mainWindow = (app?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (mainWindow == null) return;

        var confirmMsg = Services.I18nService.Instance.CurrentLanguage == "en-US"
            ? $"Are you sure you want to delete these {toDelete.Count} selected categories?\nDeleting categories will move all of their charts back to \"Uncategorized\"."
            : $"确定要删除选中的 {toDelete.Count} 个分类吗？\n删除分类将把其中的所有谱面文件移动回“未分类”。";
        var confirmed = await MessageBox.ShowDialogAsync(mainWindow, confirmMsg, true);
        if (!confirmed) return;

        StopCurrentPlayback();
        foreach (var existingChart in _allCharts)
        {
            existingChart.CleanupCoverResources();
        }

        try
        {
            int deletedCount = 0;

            foreach (var oldName in toDelete)
            {
                var rootDir = System.IO.Path.Combine(gamePath, "Custom_Albums");
                var sourceDir = GetTargetFolder(gamePath, oldName);
                if (System.IO.Directory.Exists(sourceDir))
                {
                    var searchOption = System.IO.SearchOption.TopDirectoryOnly;
                    foreach (var file in System.IO.Directory.GetFiles(sourceDir, "*.mdm", searchOption))
                    {
                        var destFile = GetAvailableChartPath(rootDir, System.IO.Path.GetFileName(file));


                        System.IO.File.Move(file, destFile);
                    }

                    System.IO.Directory.Delete(sourceDir, true);
                    deletedCount++;
                }
            }


            StatusMessage = string.Format(I18nService.Instance["Charts_DeletedGroups"], deletedCount);
            IsCategoryDeleteMode = false;

            if (toDelete.Contains(SelectedCategory))
            {
                SelectedCategory = "全部";
            }

            Reload();
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(I18nService.Instance["Charts_DeleteError"], ex.Message);
        }
    }

    // 打开单张谱面移动面板
    [RelayCommand]
    private void OpenSingleMovePanel(ChartInfo chart)
    {
        CurrentMovingChart = chart;
        IsMovePanelOpen = true;
    }

    // 打开批量移动面板
    [RelayCommand]
    private void OpenBatchMovePanel()
    {
        CurrentMovingChart = null;
        IsMovePanelOpen = true;
    }



    // 关闭移动面板
    [RelayCommand]
    private void CloseMovePanel()
    {
        CurrentMovingChart = null;
        IsMovePanelOpen = false;
    }

    // 确认移动谱面至目标分类
    [RelayCommand]
    private async Task ConfirmMoveToCategoryAsync(MoveCategoryItem item)
    {
        if (item == null) return;

        IsMovePanelOpen = false;

        if (item.IsCreateNew)
        {
            await CreateCategoryAndMoveAsync();
        }
        else
        {
            var targetCategory = item.Name;
            if (string.IsNullOrEmpty(targetCategory)) return;

            if (CurrentMovingChart != null)
            {
                await MoveSingleChartToCategoryAsync(CurrentMovingChart, targetCategory);
            }
            else
            {
                await MoveSelectedToCategoryAsync(targetCategory);
            }
        }
    }


    private static string SanitizeCategoryName(string value)
    {
        foreach (char c in System.IO.Path.GetInvalidFileNameChars())
            value = value.Replace(c, '_');

        value = value.Trim();
        return value.Replace('\\', '_').Replace('/', '_');
    }

    private static async Task WritePackJsonAsync(string targetDir, string catName)
    {
        var packJsonPath = System.IO.Path.Combine(targetDir, "pack.json");
        var packData = new
        {
            Title = catName,
            TitleColorHex = "#ffffff",
            LongTextScroll = false
        };
        var jsonStr = JsonSerializer.Serialize(packData, new JsonSerializerOptions { WriteIndented = true });
        await System.IO.File.WriteAllTextAsync(packJsonPath, jsonStr, System.Text.Encoding.UTF8);
    }

    private async Task<string?> CreateCategoryCoreAsync(Avalonia.Controls.Window mainWindow)
    {
        var gamePath = _configService.Config.GamePath;
        if (string.IsNullOrEmpty(gamePath))
        {
            StatusMessage = Services.I18nService.Instance.CurrentLanguage == "en-US" ? "Game path not set, cannot create category" : "游戏路径未设置，无法创建分类";
            return null;
        }

        var catName = await InputDialog.ShowDialogAsync(
            mainWindow,
            I18nService.Instance["Charts_New"],
            I18nService.Instance["Charts_CategoryName"]);
        if (string.IsNullOrWhiteSpace(catName))
            return null;

        catName = SanitizeCategoryName(catName);
        if (string.IsNullOrWhiteSpace(catName))
            return null;

        var targetCategory = catName;
        var targetDir = GetTargetFolder(gamePath, targetCategory);

        if (System.IO.Directory.Exists(targetDir))
        {
            await MessageBox.ShowDialogAsync(mainWindow, I18nService.Instance["Charts_Exists"]);
            return null;
        }

        try
        {
            System.IO.Directory.CreateDirectory(targetDir);
            await WritePackJsonAsync(targetDir, catName);

            StatusMessage = string.Format(I18nService.Instance["Charts_Created"], catName);
            return targetCategory;
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(I18nService.Instance["Charts_CreateError"], ex.Message);
            return null;
        }
    }

    // 当场新建分类并移动谱面
    private async Task CreateCategoryAndMoveAsync()
    {
        var app = Avalonia.Application.Current;
        var mainWindow = (app?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (mainWindow == null) return;

        var targetCategory = await CreateCategoryCoreAsync(mainWindow);
        if (string.IsNullOrEmpty(targetCategory)) return;

        if (CurrentMovingChart != null)
        {
            await MoveSingleChartToCategoryAsync(CurrentMovingChart, targetCategory);
        }
        else
        {
            await MoveSelectedToCategoryAsync(targetCategory);
        }
    }

    private static string GetTargetFolder(string gamePath, string targetCategory)
    {

        var albumsDir = System.IO.Path.Combine(gamePath, "Custom_Albums");
        return targetCategory == RootCategoryKey
            ? albumsDir
            : System.IO.Path.Combine(albumsDir, targetCategory);
    }
    // Moving charts is not permission to overwrite an unrelated file with the same name.
    private static void MoveWithoutOverwriting(string source, string destination)
    {
        var target = destination;
        for (int suffix = 1; File.Exists(target); suffix++)
            target = Path.Combine(Path.GetDirectoryName(destination)!,
                $"{Path.GetFileNameWithoutExtension(destination)} ({suffix}){Path.GetExtension(destination)}");
        File.Move(source, target);
    }

    // 移动单张谱面至特定分类
    public async Task MoveSingleChartToCategoryAsync(ChartInfo chart, string targetCategory)
    {
        if (chart == null || string.IsNullOrEmpty(targetCategory) || targetCategory == "全部") return;

        var gamePath = _configService.Config.GamePath;
        if (string.IsNullOrEmpty(gamePath)) return;

        string destFolder = GetTargetFolder(gamePath, targetCategory);

        if (!System.IO.Directory.Exists(destFolder))
        {
            System.IO.Directory.CreateDirectory(destFolder);
        }

        if (_playingChart == chart)
            StopCurrentPlayback();

        try
        {
            var destPath = System.IO.Path.Combine(destFolder, System.IO.Path.GetFileName(chart.FilePath));
            if (!string.Equals(chart.FilePath, destPath, StringComparison.OrdinalIgnoreCase))
            {
                chart.CleanupCoverResources();
                MoveWithoutOverwriting(chart.FilePath, destPath);
    
                StatusMessage = string.Format(I18nService.Instance["Charts_Moved"], GetCategoryDisplayName(targetCategory));
                Reload(CurrentPage);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ChartManager] Move single error: {ex.Message}");
            StatusMessage = string.Format(I18nService.Instance["Charts_MoveError"], ex.Message);
        }
    }

    // 批量移动选中的谱面至特定分类
    [RelayCommand]
    private async Task MoveSelectedToCategoryAsync(string targetCategory)
    {
        if (string.IsNullOrEmpty(targetCategory) || targetCategory == "全部") return;

        var toMove = _allCharts.Where(c => c.IsSelected).ToList();
        if (toMove.Count == 0) return;

        var gamePath = _configService.Config.GamePath;
        if (string.IsNullOrEmpty(gamePath)) return;

        string destFolder = GetTargetFolder(gamePath, targetCategory);

        if (!System.IO.Directory.Exists(destFolder))
        {
            System.IO.Directory.CreateDirectory(destFolder);
        }

        StopCurrentPlayback();

        int successCount = 0;
        foreach (var chart in toMove)
        {
            try
            {
                var destPath = System.IO.Path.Combine(destFolder, System.IO.Path.GetFileName(chart.FilePath));
                if (!string.Equals(chart.FilePath, destPath, StringComparison.OrdinalIgnoreCase))
                {
                    chart.CleanupCoverResources();
                    MoveWithoutOverwriting(chart.FilePath, destPath);
                    successCount++;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ChartManager] Move error: {ex.Message}");
            }
        }


        StatusMessage = string.Format(I18nService.Instance["Charts_BatchMoved"], successCount, GetCategoryDisplayName(targetCategory));
        Reload(CurrentPage);
    }

    // 新建分类的逻辑
    [RelayCommand]
    private async Task CreateCategoryAsync()
    {
        var app = Avalonia.Application.Current;
        var mainWindow = (app?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (mainWindow == null) return;

        var targetCategory = await CreateCategoryCoreAsync(mainWindow);
        if (!string.IsNullOrEmpty(targetCategory))
        {
            SelectedCategory = targetCategory;
            Reload();
        }
    }

    private bool _isUpdatingSortOptions = false;

    // 动态刷新本地化排序文本列表
    private void UpdateSortOptions()
    {
        int currentIndex = SelectedSortIndex;
        _isUpdatingSortOptions = true;
        try
        {
            SortOptions.Clear();
            SortOptions.Add(Services.I18nService.Instance["Str_343"] ?? "按名称排序");
            SortOptions.Add(Services.I18nService.Instance["Str_352"] ?? "按分类排序");
            SortOptions.Add(Services.I18nService.Instance["Str_402"] ?? "难度从高到低");
            SortOptions.Add(Services.I18nService.Instance["Str_403"] ?? "难度从低到高");
        }
        finally
        {
            _isUpdatingSortOptions = false;
        }

        if (currentIndex >= 0 && currentIndex < SortOptions.Count)
        {
            SelectedSortIndex = currentIndex;
        }
        else
        {
            SelectedSortIndex = 0;
        }
    }

    // 解析单项难度数值以供比较
    private static bool TryParseDifficulty(string? diff, out int level)
    {
        level = 0;
        if (string.IsNullOrWhiteSpace(diff)) return false;

        string part = diff;
        int colonIdx = diff.LastIndexOf(':');
        if (colonIdx >= 0 && colonIdx < diff.Length - 1)
        {
            part = diff.Substring(colonIdx + 1);
        }

        var digits = new string(part.Where(c => char.IsDigit(c) || c == '.').ToArray());
        if (string.IsNullOrEmpty(digits)) return false;

        if (double.TryParse(digits, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double d))
        {
            level = (int)Math.Floor(d);
            return true;
        }
        return false;
    }

    // 获取当前谱面所包含的最高难度
    private static int GetMaxDifficulty(ChartInfo chart)
    {
        if (chart.Difficulties == null || chart.Difficulties.Count == 0) return 0;
        int maxLevel = 0;
        foreach (var diff in chart.Difficulties)
        {
            if (TryParseDifficulty(diff, out int level))
            {
                if (level > maxLevel)
                    maxLevel = level;
            }
        }
        return maxLevel;
    }

    [RelayCommand]
    private void ToggleToolbox()
    {
        if (IsToolboxPanelOpen)
        {
            CloseToolbox();
            return;
        }
        if (!IsToolboxMinimized) GoBackToToolbox();
        RestoreToolbox();
    }

    [RelayCommand]
    private void MinimizeToolbox()
    {
        IsToolboxPanelOpen = false;
        IsToolboxMinimized = true;
    }

    [RelayCommand]
    private void CloseToolbox()
    {
        IsToolboxPanelOpen = false;
        IsToolboxMinimized = false;
        GoBackToToolbox();
    }

    [RelayCommand]
    private void RestoreToolbox()
    {
        IsToolboxPanelOpen = true;
        IsToolboxMinimized = false;
    }

    [RelayCommand]
    private void GoBackToToolbox()
    {
        ++_scanVersion;
        _duplicateScan?.Cancel();
        IsShowingDeduplication = false;
        IsDeduplicationRunning = false;
    }

    [RelayCommand]
    private void ClickDuplicateGroup(DuplicateGroupItem item)
    {
        if (item == null) return;
        MinimizeToolbox();
        // The toolbox scans the entire library. Reveal its results in a single list update.
        _deferFiltering = true;
        try
        {
            ResetFilters();
            SelectedCategory = "全部";
            SearchText = item.Name;
            CurrentPage = 1;
        }
        finally { _deferFiltering = false; }
        ApplyFilter();
    }


    [RelayCommand]
    private Task RunDeduplicationAsync() => ScanDuplicatesAsync(showResults: true);

    private void RefreshDuplicateGroupsIfNecessary()
    {
        if (DuplicateGroups.Count > 0 || IsShowingDeduplication || IsDeduplicationRunning)
            _ = ScanDuplicatesAsync(showResults: IsShowingDeduplication || IsDeduplicationRunning);
    }

    private async Task ScanDuplicatesAsync(bool showResults)
    {
        var version = ++_scanVersion;
        _duplicateScan?.Cancel();
        using var source = new CancellationTokenSource();
        _duplicateScan = source;
        var root = Path.Combine(_configService.Config.GamePath, "Custom_Albums");
        var charts = _allCharts.DistinctBy(c => c.FilePath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(c => c.FilePath, StringComparer.OrdinalIgnoreCase);
        var scan = Task.Run(async () =>
        {
            var matches = await ChartDuplicateService.FindExactCopiesAsync(root,
                charts.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), source.Token);
            return matches.Select(group =>
            {
                var copies = group.OrderBy(c => string.Equals(Path.GetDirectoryName(c.Path), root, StringComparison.OrdinalIgnoreCase))
                    .ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList();
                return new DuplicateGroupItem
                {
                    Name = charts[copies[0].Path].Name, Copies = copies,
                    Charts = copies.Select(copy => charts[copy.Path]).ToList()
                };
            }).OrderBy(g => g.Name).ToArray();
        });

        // Keep the current pane painted for short scans and replace the rows in one notification.
        if (showResults && await Task.WhenAny(scan, Task.Delay(150)) != scan && version == _scanVersion)
        {
            IsDeduplicationRunning = true;
            IsShowingDeduplication = true;
        }
        DuplicateGroupItem[] groups;
        try { groups = await scan; }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { return; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (version == _scanVersion)
            {
                IsDeduplicationRunning = false;
                StatusMessage = I18nService.Instance["Duplicate_Failed"];
            }
            return;
        }
        finally { if (_duplicateScan == source) _duplicateScan = null; }
        if (version != _scanVersion) return;
        DuplicateGroups = groups;
        IsDeduplicationRunning = false;
        if (showResults)
        {
            IsShowingDeduplication = true;
            StatusMessage = string.Format(I18nService.Instance["Str_416"], groups.Length, groups.Sum(g => g.Charts.Count));
        }
        OnPropertyChanged(nameof(ToolboxStatusString));
    }

    [RelayCommand]
    private async Task AutoDeleteExactDuplicatesAsync()
    {
        if (DuplicateGroups.Count == 0 && !IsShowingDeduplication) return;

        var root = Path.Combine(_configService.Config.GamePath, "Custom_Albums");
        var version = _scanVersion;
        var toDelete = DuplicateGroups.SelectMany(g => g.Copies.Skip(1)
            .Select((copy, i) => (Keep: g.Copies[0], Copy: copy, Chart: g.Charts[i + 1]))).ToList();

        if (toDelete.Count == 0)
        {
            StatusMessage = I18nService.Instance["Str_444"];
            return;
        }

        // 游戏运行时限制非未分类的重复谱面删除
        if (IsGameRunning() && toDelete.Any(c => !string.Equals(Path.GetDirectoryName(c.Copy.Path), root, StringComparison.OrdinalIgnoreCase)))
        {
            var curApp = Avalonia.Application.Current;
            var curWindow = (curApp?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            if (curWindow != null)
            {
                await MessageBox.ShowDialogAsync(curWindow, Services.I18nService.Instance["Str_442"]);
            }
            return;
        }

        var app = Avalonia.Application.Current;
        var mainWindow = (app?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (mainWindow == null) return;

        string confirmMsg = string.Format(I18nService.Instance["Str_445"], toDelete.Count);
            
        var confirmed = await MessageBox.ShowDialogAsync(mainWindow, confirmMsg, true);
        if (!confirmed) return;

        int deletedCount = 0;
        foreach (var (keep, copy, chart) in toDelete)
        {
            try
            {
                if (version != _scanVersion) return;
                if (await ChartDuplicateService.TryLocalDigestAsync(root, keep.Path, CancellationToken.None) != keep.Digest ||
                    await ChartDuplicateService.TryLocalDigestAsync(root, copy.Path, CancellationToken.None) != copy.Digest)
                    continue;
                if (version != _scanVersion || chart.FilePath != copy.Path) return;
                File.Delete(copy.Path);
                deletedCount++;

                _chartIndexService.RemoveFromIndex(chart.FilePath);
                _allCharts.Remove(chart);
                _filteredCharts.Remove(chart);
                Charts.Remove(chart);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Toolbox] Failed to delete exact duplicate file {chart.FilePath}: {ex.Message}");
            }
        }

        string successMsg = string.Format(Services.I18nService.Instance["Str_446"] ?? "成功删除了 {0} 个完全重复的谱面文件。", deletedCount);
        StatusMessage = successMsg;

        await RunDeduplicationAsync();
    }



    [RelayCommand]
    private void AutoSelectDuplicates(string strategy)
    {
        if (LocalDuplicatesList.Count == 0) return;

        var groups = LocalDuplicatesList.GroupBy(item => item.GroupKey);

        foreach (var grp in groups)
        {
            var itemsList = grp.ToList();
            if (itemsList.Count <= 1) continue;

            DuplicateCheckItem keepItem = itemsList[0];

            if (strategy == "keep_newest")
            {
                keepItem = itemsList.OrderByDescending(i => i.LastWriteTime).First();
            }
            else if (strategy == "keep_smallest")
            {
                keepItem = itemsList.OrderBy(i => i.FileSize).First();
            }
            else if (strategy == "keep_largest")
            {
                keepItem = itemsList.OrderByDescending(i => i.FileSize).First();
            }

            foreach (var item in itemsList)
            {
                item.IsRedundant = (item != keepItem);
            }
        }

        var temp = LocalDuplicatesList.ToList();
        LocalDuplicatesList.Clear();
        foreach (var item in temp)
        {
            LocalDuplicatesList.Add(item);
        }
    }

    [RelayCommand]
    private void ClickDuplicateChart(DuplicateCheckItem item)
    {
        if (item == null) return;

        SearchText = item.Name;
        IsToolboxPanelOpen = false;
        IsToolboxMinimized = true;
    }

    [RelayCommand]
    private async Task DeleteSelectedDuplicatesAsync()
    {
        var toDelete = LocalDuplicatesList.Where(i => i.IsRedundant).ToList();
        if (toDelete.Count == 0) return;

        // 游戏运行时限制非未分类的重复谱面删除
        if (IsGameRunning() && toDelete.Any(i => System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(i.FilePath)) != "Custom_Albums"))
        {
            var curApp = Avalonia.Application.Current;
            var curWindow = (curApp?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            if (curWindow != null)
            {
                await MessageBox.ShowDialogAsync(curWindow, Services.I18nService.Instance["Str_442"]);
            }
            return;
        }

        var app = Avalonia.Application.Current;
        var mainWindow = (app?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (mainWindow == null) return;

        string confirmTemplate = Services.I18nService.Instance["Str_421"] ?? "是否确认删除选中的 {0} 个重复谱面？\n此操作不可撤销！";
        var confirmed = await MessageBox.ShowDialogAsync(mainWindow, string.Format(confirmTemplate, toDelete.Count), true);
        if (!confirmed) return;

        int deletedCount = 0;
        foreach (var item in toDelete)
        {
            try
            {
                if (System.IO.File.Exists(item.FilePath))
                {
                    System.IO.File.Delete(item.FilePath);
                    deletedCount++;
                }

                _chartIndexService.RemoveFromIndex(item.FilePath);
                _allCharts.Remove(item.Chart);
                _filteredCharts.Remove(item.Chart);
                Charts.Remove(item.Chart);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Toolbox] Failed to delete duplicate file {item.FilePath}: {ex.Message}");
            }
        }

        string successTemplate = Services.I18nService.Instance["Str_422"] ?? "成功删除了 {0} 个重复的谱面文件。";
        StatusMessage = string.Format(successTemplate, deletedCount);

        LocalDuplicatesList.Clear();
        await RunDeduplicationAsync();
    }
}


// 分类项目数据模型包装类
public class CategoryItem : ObservableObject
{
    private string _name = string.Empty;
    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string DisplayName => Name == "全部" ? MdModManager.Services.I18nService.Instance["Str_389"] : ChartManagerViewModel.GetCategoryDisplayName(Name);

    private int _chartCount;
    public int ChartCount
    {
        get => _chartCount;
        set { if (SetProperty(ref _chartCount, value)) OnPropertyChanged(nameof(CountText)); }
    }

    public string CountText => string.Format(I18nService.Instance[ChartCount == 1 ? "Category_One" : "Category_Count"], ChartCount);

    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(CountText));
    }
    public bool IsGlobal => Name == "全部";



    public bool IsCustom => Name != "全部" && Name != ChartManagerViewModel.RootCategoryKey;

    public bool CanManage => ChartManagerViewModel.CanManageCategoryName(Name);

    private bool _isSelectedForDeletion;
    public bool IsSelectedForDeletion
    {
        get => _isSelectedForDeletion;
        set => SetProperty(ref _isSelectedForDeletion, value);
    }

    private bool _isActive;
    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }
}

// 移动目标分类项目包装类
public class MoveCategoryItem
{
    public string Name { get; set; } = string.Empty;
    public bool IsCreateNew { get; set; }

    public string DisplayName => IsCreateNew ? MdModManager.Services.I18nService.Instance["Str_391"] :
                                 (Name == "全部" ? MdModManager.Services.I18nService.Instance["Str_389"] : ChartManagerViewModel.GetCategoryDisplayName(Name));
}

// 重复谱面分组包装实体
public class DuplicateGroupItem
{
    internal List<LocalChartCopy> Copies { get; init; } = [];
    // 分组名称歌曲名
    public string Name { get; set; } = string.Empty;

    // 分组内所包含的谱面列表
    public List<ChartInfo> Charts { get; set; } = new();
}









