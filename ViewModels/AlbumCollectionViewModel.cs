using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.DependencyInjection;
using MdModManager.Models;
using MdModManager.Services;
using MdModManager.Helpers;
using System.Globalization;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;

namespace MdModManager.ViewModels;

public interface IAlbumFolder
{
    string Name { get; }
    string Description { get; }
    Bitmap? CoverImage { get; }
    bool UseGeneratedCover { get; }
}

public partial class DesignerCategoryItemViewModel : ObservableObject, IAlbumFolder
{
    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp"];
    private const int CoverDecodeWidth = 360;

    [ObservableProperty]
    private DesignerCategory _category;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(UseGeneratedCover))]
    private Bitmap? _coverImage;

    public bool UseGeneratedCover => CoverImage == null;
    public bool CoverChecked { get; private set; }
    public string Name => Category.Name;
    public string Description => Category.Description;

    public DesignerCategoryItemViewModel(DesignerCategory category)
    {
        _category = category;
    }

    public void LoadCoverImage()
    {
        if (CoverImage != null || CoverChecked) return;
        CoverChecked = true;
        try
        {
            var directory = FindPicturesPath();
            if (directory == null || FindBestCoverPath(directory, Category.Name) is not { } path)
                return;
            using var stream = File.OpenRead(path);
            CoverImage = DecodeCoverBitmap(stream);
        }
        catch (Exception ex)
        {
            Log($"Failed to load cover for '{Category.Name}': {ex.Message}");
        }
    }

    public void ReleaseResources()
    {
        CoverImage?.Dispose();
        CoverImage = null;
        CoverChecked = false;
    }

    private static string? FindPicturesPath()
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "Pictures"),
            Path.Combine(Environment.CurrentDirectory, "Pictures")
        };

        return candidates.FirstOrDefault(Directory.Exists);
    }

    private static string? FindBestCoverPath(string picturesPath, string categoryName)
    {
        var files = Directory.EnumerateFiles(picturesPath)
            .Where(path => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            .ToList();

        if (files.Count == 0)
            return null;

        var exact = files.FirstOrDefault(path =>
            string.Equals(Path.GetFileNameWithoutExtension(path), categoryName, StringComparison.OrdinalIgnoreCase));
        if (exact != null)
            return exact;

        var searchKeys = BuildSearchKeys(categoryName).ToList();
        var bestMatch = files
            .Select(path => new
            {
                Path = path,
                Score = CalculateMatchScore(Path.GetFileNameWithoutExtension(path), searchKeys)
            })
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Path.Length)
            .FirstOrDefault();

        if (bestMatch != null)
            return bestMatch.Path;

        return null;
    }

    private static int CalculateMatchScore(string fileStem, IReadOnlyCollection<string> searchKeys)
    {
        if (searchKeys.Count == 0)
            return 0;

        var normalizedStem = NormalizeName(fileStem);
        var score = 0;

        foreach (var key in searchKeys)
        {
            if (string.IsNullOrWhiteSpace(key))
                continue;

            if (string.Equals(normalizedStem, key, StringComparison.OrdinalIgnoreCase))
                score = Math.Max(score, 1000 + key.Length);
            else if (normalizedStem.Contains(key, StringComparison.OrdinalIgnoreCase))
                score = Math.Max(score, 700 + key.Length);
            else if (key.Contains(normalizedStem, StringComparison.OrdinalIgnoreCase))
                score = Math.Max(score, 500 + normalizedStem.Length);
        }

        return score;
    }

    private static IEnumerable<string> BuildSearchKeys(string categoryName)
    {
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();
        queue.Enqueue(categoryName);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            var normalized = NormalizeName(current);
            if (!string.IsNullOrWhiteSpace(normalized))
                candidates.Add(normalized);

            foreach (var variant in TrimCommonTerms(current))
            {
                var normalizedVariant = NormalizeName(variant);
                if (!string.IsNullOrWhiteSpace(normalizedVariant) && candidates.Add(normalizedVariant))
                    queue.Enqueue(variant);
            }
        }

        return candidates;
    }

    private static IEnumerable<string> TrimCommonTerms(string value)
    {
        var variants = new[]
        {
            value.Replace("B站", "哔哩哔哩", StringComparison.OrdinalIgnoreCase),
            value.Replace("哔哩哔哩", "Bilibili", StringComparison.OrdinalIgnoreCase),
            value.Replace("《", string.Empty).Replace("》", string.Empty),
            value.Replace("（", "(").Replace("）", ")"),
            value.Replace("【曲包】", string.Empty, StringComparison.OrdinalIgnoreCase),
            value.Replace("曲包", string.Empty, StringComparison.OrdinalIgnoreCase),
            value.Replace("主题包", string.Empty, StringComparison.OrdinalIgnoreCase),
            value.Replace("精选集", string.Empty, StringComparison.OrdinalIgnoreCase),
            value.Replace("个人谱面仓库", string.Empty, StringComparison.OrdinalIgnoreCase),
            value.Replace("专属谱面仓库", string.Empty, StringComparison.OrdinalIgnoreCase),
            value.Replace("谱面仓库", string.Empty, StringComparison.OrdinalIgnoreCase),
            value.Replace("仓库", string.Empty, StringComparison.OrdinalIgnoreCase),
            value.Replace("Pack", string.Empty, StringComparison.OrdinalIgnoreCase),
            value.Replace("Vol.1", string.Empty, StringComparison.OrdinalIgnoreCase),
            value.Replace("Vol.2", string.Empty, StringComparison.OrdinalIgnoreCase),
            value.Replace("Vol.3", string.Empty, StringComparison.OrdinalIgnoreCase)
        };

        return variants.Where(x => !string.IsNullOrWhiteSpace(x));
    }

    private static string NormalizeName(string value)
    {
        var normalized = value.ToLowerInvariant();
        normalized = normalized
            .Replace("b站", "哔哩哔哩", StringComparison.OrdinalIgnoreCase)
            .Replace("（", "(")
            .Replace("）", ")")
            .Replace("《", string.Empty)
            .Replace("》", string.Empty);

        return Regex.Replace(normalized, @"[\s\p{P}\p{S}_]+", string.Empty);
    }

    private static void Log(string message)
    {
        RuntimeLog.Write("AlbumCollectionVM", message);
    }

    internal static Bitmap DecodeCoverBitmap(Stream stream)
    {
        return Bitmap.DecodeToWidth(stream, CoverDecodeWidth, BitmapInterpolationMode.MediumQuality);
    }

    internal static string? ResolvePicturesPath() => FindPicturesPath();
}

public partial class CommunityCategoryItemViewModel : ObservableObject, IAlbumFolder
{
    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp"];

    public string Name { get; }
    public string RepoUrl { get; }
    public string Description => string.Empty;
    public bool UseGeneratedCover => CoverImage == null;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(UseGeneratedCover))]
    private Bitmap? _coverImage;

    public CommunityCategoryItemViewModel(string name, string repoUrl)
    {
        Name = name;
        RepoUrl = repoUrl;
    }

    public void LoadCoverImage()
    {
        if (CoverImage != null)
            return;

        var picturesPath = DesignerCategoryItemViewModel.ResolvePicturesPath();
        if (picturesPath == null)
        {
            RuntimeLog.Write("AlbumCollectionVM", $"Pictures directory not found for community item '{Name}'. Trying embedded...");
            TryLoadEmbeddedResource();
            return;
        }

        var filePath = Extensions
            .Select(ext => Path.Combine(picturesPath, Name + ext))
            .FirstOrDefault(File.Exists);

        if (filePath == null)
        {
            RuntimeLog.Write("AlbumCollectionVM", $"No community cover matched for '{Name}' in '{picturesPath}'. Trying embedded...");
            TryLoadEmbeddedResource();
            return;
        }

        try
        {
            using var stream = File.OpenRead(filePath);
            CoverImage = DesignerCategoryItemViewModel.DecodeCoverBitmap(stream);
            RuntimeLog.Write("AlbumCollectionVM", $"Loaded community cover for '{Name}': '{filePath}'");
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("AlbumCollectionVM", $"Failed to load community cover for '{Name}' from '{filePath}': {ex.Message}. Trying embedded...");
            TryLoadEmbeddedResource();
        }
    }

    private void TryLoadEmbeddedResource()
    {
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            // Try specific resource name based on community category name
            var ext = Name == "令人生草" ? ".jpg" : ".png";
            var resourceName = $"MdModManager.Pictures.{Name}{ext}";
            
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream != null)
            {
                CoverImage = DesignerCategoryItemViewModel.DecodeCoverBitmap(stream);
                RuntimeLog.Write("AlbumCollectionVM", $"Loaded embedded community cover for {Name}");
            }
            else
            {
                // Fallback to Normal.jpg if specific not found
                var fallbackName = "MdModManager.Pictures.Normal.jpg";
                using var fallbackStream = assembly.GetManifestResourceStream(fallbackName);
                if (fallbackStream != null)
                {
                    CoverImage = DesignerCategoryItemViewModel.DecodeCoverBitmap(fallbackStream);
                }
            }
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("AlbumCollectionVM", $"Failed to load embedded community cover: {ex.Message}");
        }
    }

    public void ReleaseResources()
    {
        CoverImage?.Dispose();
        CoverImage = null;
    }
}

public partial class AlbumCollectionViewModel : ObservableObject
{
    private const int UpdateNotificationDurationMs = 5000;

    private const string ViewModeGuideBadgeKey = "AlbumCollectionViewModeGuide";
    private const string LegacyViewModeGuideBadgeKey = "AlbumCollectionViewModeGuide_v1.3.1";
    private readonly IAlbumCollectionService _collectionService;
    private readonly ChartDownloadViewModel _chartDownloadViewModel;
    private readonly INotificationService _notificationService;
    private readonly IConfigService _configService;
    private static readonly SemaphoreSlim _coverSemaphore = new(7);
    private readonly SemaphoreSlim _lazyCoverLoadSemaphore = new(1, 1);
    private readonly List<DesignerCategoryItemViewModel> _allCategoriesBackup = new();
    private readonly List<DesignerCategoryItemViewModel> _allPersonalRepositoryCategoriesBackup = new();
    private readonly List<CommunityCategoryItemViewModel> _allCommunityCategoriesBackup = new();
    private static readonly Dictionary<string, int> _personalRepositoryOrderMap =
        AlbumCollectionService.PersonalRepositoryDisplayOrder
            .Select((name, index) => (name, index))
            .ToDictionary(x => x.name, x => x.index, StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, int> _tEdgeoolChildOrderMap =
        AlbumCollectionService.TEdgeoolChildCategoryNames
            .Select((name, index) => (name, index))
            .ToDictionary(x => AlbumCollectionService.NormalizeTEdgeoolName(x.name), x => x.index, StringComparer.OrdinalIgnoreCase);
    private bool _isInitialized;
    private bool _hasShownTutorial;
    private bool _isSyncing;
    private bool _isDownloadViewModelSubscribed;
    private CancellationTokenSource? _gifPlaybackCts;

    [ObservableProperty] private ObservableCollection<DesignerCategoryItemViewModel> _categories = new();
    [ObservableProperty] private ObservableCollection<DesignerCategoryItemViewModel> _personalRepositoryCategories = new();
    [ObservableProperty] private ObservableCollection<CommunityCategoryItemViewModel> _communityCategories = new();
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private double _scrollOffset;
    [ObservableProperty] private ObservableCollection<MdmcChart> _searchResults = new();

    // 仅在当前分类内分页，切换分类时复用完整的搜索结果。
    private List<MdmcChart> _matchingCharts = new();

    [ObservableProperty] private int _selectedSection;
    [RelayCommand]
    private Task OpenFolderAsync(IAlbumFolder item) => item switch
    {
        DesignerCategoryItemViewModel pack => OpenCategoryAsync(pack),
        CommunityCategoryItemViewModel community => OpenCommunityCategoryAsync(community),
        _ => Task.CompletedTask
    };

    public bool ShowPacks => SelectedSection is 0 or 1 && Categories.Count > 0;
    public bool ShowPersonal => SelectedSection is 0 or 2 && PersonalRepositoryCategories.Count > 0;
    public bool ShowCommunity => SelectedSection is 0 or 3 && CommunityCategories.Count > 0;
    public bool ShowEmptySection => !IsLoading && !ShowPacks && !ShowPersonal && !ShowCommunity && !HasSearchResults;
    public int FolderCount => Categories.Count + PersonalRepositoryCategories.Count + CommunityCategories.Count;

    private void UpdateSections()
    {
        OnPropertyChanged(nameof(ShowPacks));
        OnPropertyChanged(nameof(ShowPersonal));
        OnPropertyChanged(nameof(ShowCommunity));
        OnPropertyChanged(nameof(ShowEmptySection));
        OnPropertyChanged(nameof(FolderCount));
    }

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(ShowEmptySection));

    partial void OnSelectedSectionChanged(int value)
    {
        UpdateSections();
        ScrollOffset = 0;
        if (IsSearching) _ = FilterChartResultsAsync();
    }

    private Task FilterChartResultsAsync()
    {
        _gifPlaybackCts?.Cancel();
        _chartDownloadViewModel.StopPlayback();
        _allSearchItemsBackup = _matchingCharts.Where(chart => SelectedSection switch
        {
            1 => !chart.IsCommunitySource && !AlbumCollectionService.IsPersonalRepositoryName(chart.SourceCategoryName),
            2 => !chart.IsCommunitySource && AlbumCollectionService.IsPersonalRepositoryName(chart.SourceCategoryName),
            3 => chart.IsCommunitySource,
            _ => true
        }).ToList();
        _lastChartCount = _allSearchItemsBackup.Count;
        TotalPages = Math.Max(1, (_lastChartCount + PageSize - 1) / PageSize);
        _loadedPages.Clear();
        return LoadPageAsync(1);
    }

    public bool HasSearchResults => SearchResults.Count > 0;

    // 分页与内存管理
    private List<MdmcChart> _allSearchItemsBackup = new();
    private readonly List<int> _loadedPages = new();
    private const int PageSize = 12;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadNext))]
    [NotifyPropertyChangedFor(nameof(CanLoadPrev))]
    private int _currentPage = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadNext))]
    [NotifyPropertyChangedFor(nameof(CanLoadPrev))]
    private int _totalPages = 1;

    [ObservableProperty] private string _jumpPageText = string.Empty;
    [ObservableProperty] private bool _isEditingPageNumber = false;
    [ObservableProperty] private double? _requestedSearchScrollY;
    [ObservableProperty] private bool _showViewModeGuide;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ViewModeToolTip))]
    [NotifyPropertyChangedFor(nameof(ViewModeIconData))]
    private bool _isListMode;

    partial void OnCurrentPageChanged(int value)
    {
        JumpPageText = value.ToString();
    }

    partial void OnIsListModeChanged(bool value)
    {
        if (_configService.Config.AlbumCollectionListMode != value)
        {
            _configService.Config.AlbumCollectionListMode = value;
            _ = _configService.SaveAsync();
        }

        if (!value)
            return;

        foreach (var item in _allCategoriesBackup)
            item.ReleaseResources();

        foreach (var item in _allPersonalRepositoryCategoriesBackup)
            item.ReleaseResources();

        foreach (var item in _allCommunityCategoriesBackup)
            item.ReleaseResources();
    }

    public bool CanLoadNext => CurrentPage < TotalPages && !IsLoading;
    public bool CanLoadPrev => CurrentPage > 1 && !IsLoading;
    public string ViewModeToolTip => I18nService.Instance[IsListMode ? "Album_Grid" : "Album_List"];
    public string ViewModeIconData => IsListMode
        ? "M796.444444 1024 227.555556 1024C102.4 1024 0 921.6 0 796.444444L0 227.555556C0 102.4 102.4 0 227.555556 0L796.444444 0C921.6 0 1024 102.4 1024 227.555556L1024 796.444444C1024 921.6 921.6 1024 796.444444 1024ZM910.222222 227.555556C910.222222 164.807111 859.192889 113.777778 796.444444 113.777778L227.555556 113.777778C164.807111 113.777778 113.777778 164.807111 113.777778 227.555556L113.777778 796.444444C113.777778 859.192889 164.807111 910.222222 227.555556 910.222222L796.444444 910.222222C859.192889 910.222222 910.222222 859.192889 910.222222 796.444444L910.222222 227.555556ZM739.555556 796.444444 512 796.444444C480.711111 796.444444 455.111111 770.844444 455.111111 739.555556 455.111111 708.266667 480.711111 682.666667 512 682.666667L739.555556 682.666667C770.844444 682.666667 796.444444 708.266667 796.444444 739.555556 796.444444 770.844444 770.844444 796.444444 739.555556 796.444444ZM739.555556 568.888889 512 568.888889C480.711111 568.888889 455.111111 543.288889 455.111111 512 455.111111 480.711111 480.711111 455.111111 512 455.111111L739.555556 455.111111C770.844444 455.111111 796.444444 480.711111 796.444444 512 796.444444 543.288889 770.844444 568.888889 739.555556 568.888889ZM739.555556 341.333333 512 341.333333C480.711111 341.333333 455.111111 315.733333 455.111111 284.444444 455.111111 253.155556 480.711111 227.555556 512 227.555556L739.555556 227.555556C770.844444 227.555556 796.444444 253.155556 796.444444 284.444444 796.444444 315.733333 770.844444 341.333333 739.555556 341.333333ZM284.444444 796.444444C253.041778 796.444444 227.555556 770.958222 227.555556 739.555556 227.555556 708.152889 253.041778 682.666667 284.444444 682.666667 315.847111 682.666667 341.333333 708.152889 341.333333 739.555556 341.333333 770.958222 315.847111 796.444444 284.444444 796.444444ZM284.444444 568.888889C253.041778 568.888889 227.555556 543.402667 227.555556 512 227.555556 480.597333 253.041778 455.111111 284.444444 455.111111 315.847111 455.111111 341.333333 480.597333 341.333333 512 341.333333 543.402667 315.847111 568.888889 284.444444 568.888889ZM284.444444 341.333333C253.041778 341.333333 227.555556 315.847111 227.555556 284.444444 227.555556 253.041778 253.041778 227.555556 284.444444 227.555556 315.847111 227.555556 341.333333 253.041778 341.333333 284.444444 341.333333 315.847111 315.847111 341.333333 284.444444 341.333333Z"
        : "M905.846154 0h-708.923077A196.923077 196.923077 0 0 0 0 196.923077v630.153846A196.923077 196.923077 0 0 0 196.923077 1024h708.923077a196.923077 196.923077 0 0 0 196.923077-196.923077v-630.153846A196.923077 196.923077 0 0 0 905.846154 0z m-708.923077 945.230769A118.153846 118.153846 0 0 1 78.769231 827.076923v-630.153846A118.153846 118.153846 0 0 1 196.923077 78.769231h708.923077A118.153846 118.153846 0 0 1 1024 196.923077V472.615385a464.738462 464.738462 0 0 0-393.846154 454.498461V945.230769z m708.923077 0H708.923077v-18.904615A385.969231 385.969231 0 0 1 1024 551.384615v275.692308a118.153846 118.153846 0 0 1-118.153846 118.153846z M393.846154 236.307692a157.538462 157.538462 0 1 0 157.538461 157.538462 157.538462 157.538462 0 0 0-157.538461-157.538462z m0 236.307693a78.769231 78.769231 0 1 1 78.769231-78.769231 78.769231 78.769231 0 0 1-78.769231 78.769231z";

    public Task EnsureCategoryCoversLoadedAsync(IEnumerable<DesignerCategoryItemViewModel> items)
        => EnsureCoverItemsLoadedCoreAsync(items.Cast<object>().ToList());

    public Task EnsureCommunityCoversLoadedAsync(IEnumerable<CommunityCategoryItemViewModel> items)
        => EnsureCoverItemsLoadedCoreAsync(items.Cast<object>().ToList());

    [RelayCommand]
    private async Task ToggleListMode()
    {
        if (ShowViewModeGuide)
        {
            ShowViewModeGuide = false;
            await DismissOneTimeBadgeAsync(ViewModeGuideBadgeKey);
        }

        IsListMode = !IsListMode;
    }

    [RelayCommand]
    private async Task LoadNextPage()
    {
        if (CanLoadNext) await LoadPageAsync(CurrentPage + 1);
    }

    [RelayCommand]
    private async Task LoadPrevPage()
    {
        if (CanLoadPrev) await LoadPageAsync(CurrentPage - 1);
    }

    [RelayCommand]
    private async Task LoadFirstPage() => await LoadPageAsync(1);

    [RelayCommand]
    private async Task LoadLastPage() => await LoadPageAsync(TotalPages);

    [RelayCommand]
    private void StartEditPage()
    {
        JumpPageText = CurrentPage.ToString();
        IsEditingPageNumber = true;
    }

    [RelayCommand]
    private void CancelEditPage()
    {
        JumpPageText = CurrentPage.ToString();
        IsEditingPageNumber = false;
    }

    [RelayCommand]
    private async Task JumpPage()
    {
        if (!IsEditingPageNumber) return;
        var text = JumpPageText;
        IsEditingPageNumber = false;
        if (int.TryParse(text, out int targetPage))
        {
            targetPage = Math.Clamp(targetPage, 1, TotalPages);
            await LoadPageAsync(targetPage);
        }
    }

    private async Task LoadPageAsync(int page)
    {
        CurrentPage = page;

        // LRU 页面缓存管理
        if (!_loadedPages.Contains(page))
        {
            _loadedPages.Add(page);
        }
        else
        {
            _loadedPages.Remove(page);
            _loadedPages.Add(page);
        }

        if (_loadedPages.Count > 5)
        {
            int oldestPage = _loadedPages[0];
            _loadedPages.RemoveAt(0);

            // 清理旧页面覆盖图片
            var oldItems = _allSearchItemsBackup.Skip((oldestPage - 1) * PageSize).Take(PageSize);
            foreach (var item in oldItems)
            {
                item.CoverImage = null;
            }
            RuntimeLog.Write("AlbumCollectionVM", $"Evicted page {oldestPage} covers from memory.");
        }

        var pageItems = _allSearchItemsBackup.Skip((page - 1) * PageSize).Take(PageSize).ToList();

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            SearchResults.Clear();
            foreach (var chart in pageItems)
            {
                SearchResults.Add(chart);
            }
            OnPropertyChanged(nameof(HasSearchResults));
            OnPropertyChanged(nameof(ShowEmptySection));
            UpdateStatusMessage();
            RequestedSearchScrollY = 0;

            // 异步加载该页面的封面
            _ = LoadSearchResultsCoversAsync(pageItems);
            _ = EnableAnimatedCoversDeferredAsync(pageItems);
        });
    }

    private async Task EnsureCoverItemsLoadedCoreAsync(IReadOnlyList<object> items)
    {
        if (IsListMode)
            return;

        if (items.Count == 0)
            return;

        if (!await _lazyCoverLoadSemaphore.WaitAsync(0))
            return;

        try
        {
            var tasks = new List<Task>();
            foreach (var item in items)
            {
                switch (item)
                {
                    case DesignerCategoryItemViewModel designer when !designer.CoverChecked:
                        tasks.Add(Task.Run(async () =>
                        {
                            await _coverSemaphore.WaitAsync();
                            try { designer.LoadCoverImage(); } finally { _coverSemaphore.Release(); }
                        }));
                        break;
                    case CommunityCategoryItemViewModel community when community.CoverImage == null:
                        tasks.Add(Task.Run(async () =>
                        {
                            await _coverSemaphore.WaitAsync();
                            try { community.LoadCoverImage(); } finally { _coverSemaphore.Release(); }
                        }));
                        break;
                }
            }

            if (tasks.Count > 0)
                await Task.WhenAll(tasks);
        }
        finally
        {
            _lazyCoverLoadSemaphore.Release();
        }
    }

    [ObservableProperty]
    private string _searchText = string.Empty;

    // 搜索草稿
    [ObservableProperty]
    private string _searchDraftText = string.Empty;

    // 是否正在由于搜索而过滤
    [ObservableProperty]
    private bool _isSearching;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    // 搜索时的取消令牌
    private CancellationTokenSource? _searchCts;

    partial void OnSearchTextChanged(string value)
    {
        if (SearchDraftText != value)
        {
            SearchDraftText = value;
        }
        _ = SearchAndFilterAsync(value);
    }

    public AlbumCollectionViewModel(IAlbumCollectionService collectionService, INotificationService notificationService, IConfigService configService)
    {
        _collectionService = collectionService;
        _notificationService = notificationService;
        _configService = configService;
        _chartDownloadViewModel = Ioc.Default.GetRequiredService<ChartDownloadViewModel>();
        _isListMode = _configService.Config.AlbumCollectionListMode;
        _showViewModeGuide = !_isListMode && ShouldShowOneTimeBadge(ViewModeGuideBadgeKey);
    }

    private bool ShouldShowOneTimeBadge(string badgeKey)
        => !_configService.Config.DismissedBadges.Contains(badgeKey)
           && _configService.Config.DismissedBadges.Contains(LegacyViewModeGuideBadgeKey) == false;

    private async Task DismissOneTimeBadgeAsync(string badgeKey)
    {
        if (_configService.Config.DismissedBadges.Contains(badgeKey))
            return;

        _configService.Config.DismissedBadges.Add(badgeKey);
        await _configService.SaveAsync();
    }

    private void OnDownloadViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChartDownloadViewModel.PreviewStatusText))
        {
            UpdateStatusMessage();
        }
    }

    private int _lastChartCount = 0;
    private void UpdateStatusMessage()
    {
        // 只有在正在缓冲或正在播放时，才优先显示试听状态
        var previewText = _chartDownloadViewModel.PreviewStatusText;
        if (!string.IsNullOrEmpty(previewText) && (previewText.Contains("正在缓冲") || previewText.Contains("正在播放")))
        {
            StatusMessage = previewText;
            return;
        }

        if (IsSearching)
        {
            StatusMessage = I18nService.Instance.CurrentLanguage == "en-US"
                ? $"{_lastChartCount} charts" : $"匹配 {_lastChartCount} 张谱面";
            return;
        }

        StatusMessage = string.Empty;
    }

    private async Task SearchAndFilterAsync(string query)
    {
        _searchCts?.Cancel();
        _gifPlaybackCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        try
        {
            await Task.Delay(300, ct); // 300ms 防抖
            
            _chartDownloadViewModel.StopPlayback();
            
            if (string.IsNullOrWhiteSpace(query))
            {
                IsSearching = false;
                RestoreOriginalCollections();
                return;
            }

            IsSearching = true;
            
            if (_allCategoriesBackup.Count == 0 && Categories.Count > 0) _allCategoriesBackup.AddRange(Categories);
            if (_allPersonalRepositoryCategoriesBackup.Count == 0 && PersonalRepositoryCategories.Count > 0) _allPersonalRepositoryCategoriesBackup.AddRange(PersonalRepositoryCategories);
            if (_allCommunityCategoriesBackup.Count == 0 && CommunityCategories.Count > 0) _allCommunityCategoriesBackup.AddRange(CommunityCategories);

            var normalizedQuery = query.Trim().ToLowerInvariant();

            // 1. 搜索设计师谱面
            var designerResults = await _collectionService.SearchChartsAsync(normalizedQuery);
            if (ct.IsCancellationRequested) return;

            // 2. 搜索群友自制谱面
            var communitySearchResults = await _collectionService.SearchCommunityChartsAsync(normalizedQuery);
            if (ct.IsCancellationRequested) return;

            // 3. 构建统一的谱面搜索结果列表
            var allChartResults = new List<MdmcChart>();
            
            // 映射设计师谱面
            foreach (var (cat, chart) in designerResults)
            {
                allChartResults.Add(new MdmcChart
                {
                    Id = chart.Id,
                    Title = chart.Title,
                    Artist = chart.Artist,
                    Charter = chart.Author,
                    Bpm = chart.Bpm,
                    CustomCoverUrl = chart.CoverUrl,
                    ResolvedCoverSource = chart.CoverUrl,
                    CustomDemoUrl = chart.DemoUrl,
                    CustomDemoMp3Url = chart.DemoMp3Url,
                    CustomDownloadUrl = chart.DownloadUrl,
                    SourceCategoryName = cat.Name,
                    IsCommunitySource = false,
                    Sheets = ExtractDifficultySheets(chart),
                    SearchText = query // 用于粉色高亮
                });
            }

            // 添加群友谱面
            foreach (var (catName, chart) in communitySearchResults)
            {
                chart.SearchText = query; // 用于粉色高亮
                chart.SourceCategoryName = catName;
                chart.IsCommunitySource = true;
                ChartCoverSourceResolver.ApplyDirectCoverSource(chart);
                allChartResults.Add(chart);
            }

            // 4. 计算匹配的分类，用于保留文件夹显示
            var matchingDesignerCategoryNames = designerResults.Select(r => r.Category.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var matchingCommunityCategoryNames = communitySearchResults.Select(r => r.CategoryName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var hasMatchingTEdgeoolChild =
                matchingDesignerCategoryNames.Any(AlbumCollectionService.IsTEdgeoolChildCategoryName) ||
                AlbumCollectionService.TEdgeoolGroupName.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase);

            var filteredCats = _allCategoriesBackup.Where(catVM => 
                catVM.Category.Name?.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase) == true ||
                matchingDesignerCategoryNames.Contains(catVM.Category.Name ?? string.Empty) ||
                (hasMatchingTEdgeoolChild && AlbumCollectionService.IsTEdgeoolGroupName(catVM.Category.Name))
            ).ToList();

            var filteredPersonalRepoCats = _allPersonalRepositoryCategoriesBackup.Where(catVM =>
                catVM.Category.Name?.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase) == true ||
                matchingDesignerCategoryNames.Contains(catVM.Category.Name ?? string.Empty)
            )
            .OrderBy(GetPersonalRepositorySortIndex)
            .ThenBy(x => x.Category.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

            var filteredCommCats = _allCommunityCategoriesBackup.Where(catVM => 
                catVM.Name?.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase) == true ||
                matchingCommunityCategoryNames.Contains(catVM.Name ?? string.Empty)
            ).ToList();

            if (ct.IsCancellationRequested) return;

            _matchingCharts = allChartResults;
            Categories.Clear();
            foreach (var cat in filteredCats) Categories.Add(cat);
            PersonalRepositoryCategories.Clear();
            foreach (var cat in filteredPersonalRepoCats) PersonalRepositoryCategories.Add(cat);
            CommunityCategories.Clear();
            foreach (var cat in filteredCommCats) CommunityCategories.Add(cat);
            UpdateSections();
            await FilterChartResultsAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            RuntimeLog.Write("AlbumCollectionVM", $"Search filtering failed: {ex.Message}");
        }
    }

    private async Task LoadSearchResultsCoversAsync(List<MdmcChart> charts)
    {
        var tasks = charts.Select(async chart =>
        {
            if (chart.HasDisplayCoverSource || string.IsNullOrEmpty(chart.CoverUrl)) return;
            await _coverSemaphore.WaitAsync();
            try
            {
                await ChartCoverSourceResolver.EnsureResolvedAsync(chart);
            }
            catch { }
            finally { _coverSemaphore.Release(); }
        });
        await Task.WhenAll(tasks);
    }

    private async Task EnableAnimatedCoversDeferredAsync(IEnumerable<MdmcChart> pageCharts)
    {
        _gifPlaybackCts?.Cancel();
        _gifPlaybackCts?.Dispose();
        _gifPlaybackCts = new CancellationTokenSource();
        var ct = _gifPlaybackCts.Token;

        try
        {
            await Task.Delay(350, ct);
            foreach (var chart in pageCharts)
            {
                if (ct.IsCancellationRequested) break;

                if (!chart.HasAnimatedDisplayCoverSource)
                {
                    chart.IsAnimatedCoverPlaybackEnabled = true;
                    continue;
                }

                // GIF 封面：后台下载至本地临时文件后启用动画
                try
                {
                    var localSource = await ChartCoverSourceResolver.PrepareAnimatedSourceAsync(
                        chart.DisplayCoverSource, ct);

                    if (!string.IsNullOrWhiteSpace(localSource) && !ct.IsCancellationRequested)
                    {
                        // 先让 Image 可见，再设置源以正常播放动画
                        chart.IsAnimatedCoverPlaybackEnabled = true;
                        chart.ResolvedCoverSource = localSource;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void RestoreOriginalCollections()
    {
        _gifPlaybackCts?.Cancel();
        _chartDownloadViewModel.StopPlayback();
        foreach (var item in _matchingCharts)
        {
            item.CoverImage = null;
        }
        _allSearchItemsBackup.Clear();
        _matchingCharts.Clear();
        _loadedPages.Clear();
        CurrentPage = 1;
        TotalPages = 1;

        SearchResults.Clear();
        OnPropertyChanged(nameof(HasSearchResults));

        if (_allCategoriesBackup.Count > 0)
        {
            Categories.Clear();
            foreach (var cat in _allCategoriesBackup) Categories.Add(cat);
        }
        if (_allPersonalRepositoryCategoriesBackup.Count > 0)
        {
            PersonalRepositoryCategories.Clear();
            foreach (var cat in _allPersonalRepositoryCategoriesBackup) PersonalRepositoryCategories.Add(cat);
        }
        if (_allCommunityCategoriesBackup.Count > 0)
        {
            CommunityCategories.Clear();
            foreach (var cat in _allCommunityCategoriesBackup) CommunityCategories.Add(cat);
        }
        UpdateSections();
        UpdateStatusMessage();
    }


    // 应用搜索
    public void ApplySearch()
    {
        var newQuery = SearchDraftText?.Trim() ?? string.Empty;
        if (newQuery == SearchText) return;
        SearchText = newQuery;
    }

    [RelayCommand]
    public void ClearSearch()
    {
        SearchDraftText = string.Empty;
        SearchText = string.Empty;
    }

    [RelayCommand]
    private async Task DownloadPictures()
    {
        try
        {
            var targetDir = Path.Combine(AppContext.BaseDirectory, "Pictures");
            if (!Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir);

            var baseHost = MirrorDomainRegistry.GetSuzimoHostOrDefault();
            var infoDomain = MirrorDomainRegistry.GetAlbumInfoDomainOrDefault();
            var downloadDomain = MirrorDomainRegistry.GetAlbumDownloadDomainOrDefault();

            using var client = HttpHelper.CreateOptimizedClient(TimeSpan.FromSeconds(30));
            // 清除默认的 mdmc 引用来源，设置为自己的域名，防止 CDN 防盗链拦截
            client.DefaultRequestHeaders.Referrer = new Uri($"https://{baseHost}/");

            // 1. 获取远端 Pictures 目录下的所有文件清单
            var listUrl = $"https://{infoDomain}/api/list_pictures";
            var remoteFiles = new List<string>();
            try
            {
                var json = await client.GetStringAsync(listUrl);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("files", out var filesArray))
                {
                    foreach (var item in filesArray.EnumerateArray())
                    {
                        var fileName = item.GetString();
                        if (!string.IsNullOrEmpty(fileName)) remoteFiles.Add(fileName);
                    }
                }
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("DownloadPictures", $"获取远端清单失败: {ex.Message}");
                _notificationService.ShowFailure("同步失败", "无法获取远端文件清单，请检查网络或 Worker 配置。");
                return;
            }

            if (remoteFiles.Count == 0)
            {
                _notificationService.ShowSuccess("远端仓库目前没有任何封面。");
                return;
            }

            // 2. 检查本地已经存在的文件 (全名匹配)
            var localFiles = new HashSet<string>(
                Directory.GetFiles(targetDir).Select(f => Path.GetFileName(f) ?? string.Empty), 
                StringComparer.OrdinalIgnoreCase);

            // 3. 找出当前可见曲包、虚拟子曲包对应的缺失远端封面
            var desiredCoverNames = GetDesiredAlbumCoverNames();
            var missingFiles = remoteFiles
                .Where(f => !localFiles.Contains(f))
                .Where(f => desiredCoverNames.Contains(NormalizeCoverName(Path.GetFileNameWithoutExtension(f))))
                .ToList();
            
            if (missingFiles.Count == 0)
            {
                _notificationService.ShowSuccess("所有封面均已同步至最新，无需更新！");
                return;
            }

            var notification = _notificationService.ShowPersistentProgress($"准备同步 {missingFiles.Count} 个新封面...");
            
            int successCount = 0;
            int failCount = 0;

            for (int i = 0; i < missingFiles.Count; i++)
            {
                var fileName = missingFiles[i];
                // 确保在主线程更新 UI
                Avalonia.Threading.Dispatcher.UIThread.Post(() => {
                    notification.ProgressValue = (double)i / missingFiles.Count * 100;
                    notification.Message = $"正在同步封面: {fileName} ({i + 1}/{missingFiles.Count})";
                });

                var encodedName = Uri.EscapeDataString(fileName);
                var url = $"https://{downloadDomain}/Pictures/{encodedName}";
                
                if (_configService.Config.DownloadSource != "suzimo")
                {
                    url = GitHubMirrorHelper.ApplyMirror(url, _configService.Config.DownloadSource);
                }

                try
                {
                    using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                    if (response.IsSuccessStatusCode)
                    {
                        var targetPath = Path.Combine(targetDir, fileName);
                        using var fs = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None);
                        await response.Content.CopyToAsync(fs);
                        successCount++;
                    }
                    else
                    {
                        failCount++;
                        RuntimeLog.Write("DownloadPictures", $"[FAILURE] 无法下载: {fileName} (HTTP {response.StatusCode})");
                    }
                }
                catch (Exception ex)
                {
                    failCount++;
                    RuntimeLog.Write("DownloadPictures", $"[ERROR] 下载异常 {fileName}: {ex.Message}");
                }
            }

            _notificationService.RemoveNotification(notification);

            if (failCount > 0)
            {
                _notificationService.ShowInfo($"同步完成！成功 {successCount} 个，失败 {failCount} 个。", 3000);
            }
            else
            {
                _notificationService.ShowSuccess($"同步完成！成功下载 {successCount} 个新封面。");
            }

            // 4. 刷新封面 (先释放旧资源，再重新加载)
            foreach (var cat in EnumerateDesignerCategoryItemsForCoverRefresh())
            {
                cat.ReleaseResources();
                cat.LoadCoverImage();
            }
            foreach (var cat in CommunityCategories) { cat.ReleaseResources(); cat.LoadCoverImage(); }
        }
        catch (Exception ex)
        {
            _notificationService.ShowFailure("操作失败", ex.Message);
        }
    }

    private HashSet<string> GetDesiredAlbumCoverNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in EnumerateDesignerCategoryItemsForCoverRefresh())
        {
            if (!string.IsNullOrWhiteSpace(item.Category.Name))
                names.Add(NormalizeCoverName(item.Category.Name));
        }

        foreach (var item in CommunityCategories)
        {
            if (!string.IsNullOrWhiteSpace(item.Name))
                names.Add(NormalizeCoverName(item.Name));
        }

        return names;
    }

    private IEnumerable<DesignerCategoryItemViewModel> EnumerateDesignerCategoryItemsForCoverRefresh()
    {
        foreach (var item in Categories)
        {
            yield return item;

            foreach (var child in item.Category.SubCategories)
                yield return new DesignerCategoryItemViewModel(child);
        }

        foreach (var item in PersonalRepositoryCategories)
        {
            yield return item;

            foreach (var child in item.Category.SubCategories)
                yield return new DesignerCategoryItemViewModel(child);
        }
    }

    private static string NormalizeCoverName(string? name)
        => AlbumCollectionService.NormalizeTEdgeoolName(name);


    // ── 试听与下载命令 (转发自 ChartDownloadViewModel) ───────────────────
    public ChartDownloadViewModel ChartDownload => _chartDownloadViewModel;

    public IAsyncRelayCommand<MdmcChart> TogglePreviewCommand => 
        Ioc.Default.GetRequiredService<ChartDownloadViewModel>().TogglePreviewCommand;
    
    public IAsyncRelayCommand<MdmcChart> DownloadChartCommand => 
        Ioc.Default.GetRequiredService<ChartDownloadViewModel>().DownloadChartCommand;


    public async Task InitializeAsync()
    {
        // 检测并弹出QQ群谱面教程
        if (!_hasShownTutorial && !_configService.Config.SuppressAlbumCollectionTutorial)
        {
            _hasShownTutorial = true;
            var mainWindow = Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop ? desktop.MainWindow : null;
            if (mainWindow != null)
            {
                var title = I18nService.Instance["Tutorial_Title"] ?? "教程提示";
                var message = I18nService.Instance["Tutorial_AlbumCollection"];
                bool dontRemind = await Views.TutorialDialog.ShowDialogAsync(mainWindow, title, message);
                if (dontRemind)
                {
                    _configService.Config.SuppressAlbumCollectionTutorial = true;
                    await _configService.SaveAsync();
                }
            }
        }

        if (_isInitialized && (Categories.Count > 0 || PersonalRepositoryCategories.Count > 0 || CommunityCategories.Count > 0))
        {
            EnsureDownloadViewModelSubscription();
            IsLoading = false;
            var baselineCollections = await _collectionService.GetLocalCollectionsAsync();
            StartBackgroundSync(baselineCollections);
            return;
        }

        if (!_isSyncing)
        {
            ReleaseResources();
        }

        EnsureDownloadViewModelSubscription();

        IsLoading = true;
        // 1. 优先加载本地缓存数据 (如果有的话)
        var collections = await _collectionService.GetLocalCollectionsAsync();
        await LoadCategoriesAsync(collections);
        
        if (FolderCount > 0)
        {
            IsLoading = false; // 有本地数据先展示
        }

        // 2. 后台静默全量刷新
        StartBackgroundSync(collections);
    }

    private void EnsureDownloadViewModelSubscription()
    {
        if (_isDownloadViewModelSubscribed)
            return;

        _chartDownloadViewModel.PropertyChanged += OnDownloadViewModelPropertyChanged;
        _isDownloadViewModelSubscribed = true;
    }

    private void StartBackgroundSync(List<DesignerCategory> baselineCollections)
    {
        if (_isSyncing)
            return;

        _isSyncing = true;

        _ = Task.Run(async () =>
        {
            try
            {
                // 首先同步总目录表
                var remoteCollections = await _collectionService.GetCollectionsAsync();
                
                // 比对并刷新目录显示
                var remoteNames = remoteCollections.Select(c => c.Name).ToList();
                var localNames = baselineCollections.Select(c => c.Name).ToList();
                var remoteNameSet = remoteNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var localNameSet = localNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var addedNames = remoteNames
                    .Where(name => !localNameSet.Contains(name))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var removedNames = localNames
                    .Where(name => !remoteNameSet.Contains(name))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var orderOrMetadataChanged =
                    addedNames.Count == 0 &&
                    removedNames.Count == 0 &&
                    (remoteNames.Count != localNames.Count || !remoteNames.SequenceEqual(localNames));

                if (addedNames.Count > 0)
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
                    {
                        await LoadCategoriesAsync(remoteCollections);
                        _notificationService?.ShowSuccess($"发现新增曲包：《{string.Join("》《", addedNames)}》", UpdateNotificationDurationMs);
                    });
                }
                else if (orderOrMetadataChanged)
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
                    {
                        await LoadCategoriesAsync(remoteCollections);
                    });
                }

                // 核心优化：全量预取所有曲包的歌曲索引 (Index Sync)
                // 这样进入具体文件夹就是瞬开，且全局搜索速度极快且数据最新
                var baselineCollectionNames = baselineCollections
                    .Select(c => c.Name)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                var syncTasks = remoteCollections.Select(async col => 
                {
                    var hadLocalSnapshot = baselineCollectionNames.Contains(col.Name) && File.Exists(GetCollectionIndexCachePath(col.Name));
                    List<DesignerChart> localCharts = hadLocalSnapshot
                        ? await _collectionService.GetLocalChartsAsync(col.Name)
                        : new List<DesignerChart>();

                    try
                    {
                        var charts = await _collectionService.GetChartsAsync(col.Name);
                        var contentUpdated = hadLocalSnapshot && DesignerChartUpdateComparer.HasChartListChanged(localCharts, charts);
                        return (Category: col, HasCharts: charts.Count > 0, ContentUpdated: contentUpdated);
                    }
                    catch
                    {
                        return (Category: col, HasCharts: true, ContentUpdated: false);
                    }
                }).ToList();

                // 同时同步社区曲包
                var communityTasks = AlbumCollectionService.CommunityConfigs.Select(async config =>
                {
                    var cachePath = Path.Combine(AppContext.BaseDirectory, "Cache", "CommunityIndexes", $"{config.Name}.json");
                    var hadLocalSnapshot = File.Exists(cachePath);
                    List<MdmcChart> localCharts = hadLocalSnapshot
                        ? await _collectionService.GetLocalCommunityChartsAsync(config.Name)
                        : new List<MdmcChart>();

                    try
                    {
                        var charts = await _collectionService.GetCommunityChartsAsync(config.Name, config.RepoUrl);
                        var contentUpdated = hadLocalSnapshot && DesignerChartUpdateComparer.HasChartListChanged(localCharts, charts);
                        return (CategoryName: config.Name, ContentUpdated: contentUpdated);
                    }
                    catch
                    {
                        return (CategoryName: config.Name, ContentUpdated: false);
                    }
                }).ToList();

                var syncResults = await Task.WhenAll(syncTasks);
                var communitySyncResults = await Task.WhenAll(communityTasks);

                var updatedCollections = syncResults
                    .Where(x => x.ContentUpdated)
                    .Select(x => x.Category.Name)
                    .Concat(communitySyncResults.Where(x => x.ContentUpdated).Select(x => x.CategoryName))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var survivingCollections = syncResults
                    .Where(x => x.HasCharts)
                    .Select(x => x.Category)
                    .ToList();

                if (updatedCollections.Count > 0)
                {
                    var updateMessage = BuildUpdatedCollectionsMessage(updatedCollections);
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        _notificationService?.ShowSuccess(updateMessage, UpdateNotificationDurationMs);
                    });
                }

                if (survivingCollections.Count != remoteCollections.Count)
                {
                    await _collectionService.SaveCollectionsCacheAsync(survivingCollections);

                    Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
                    {
                        await LoadCategoriesAsync(survivingCollections);
                        _notificationService?.ShowSuccess("检测到远端有曲包已删除，目录已自动同步。", UpdateNotificationDurationMs);
                    });
                }

                Log("Full background sync completed: All indexes are now up-to-date locally.");
            }
            catch (Exception ex) { Log($"Failed to sync collections in background: {ex.Message}"); }
            finally 
            { 
                _isSyncing = false;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => { IsLoading = false; _isInitialized = true; }); 
            }
        });
    }

    private static string GetCollectionIndexCachePath(string categoryName)
        => Path.Combine(AppContext.BaseDirectory, "Cache", "CollectionIndexes", $"{categoryName}.json");

    private static string BuildUpdatedCollectionsMessage(IReadOnlyList<string> updatedCollections)
    {
        if (updatedCollections.Count <= 3)
        {
            return $"检测到曲包内容更新：《{string.Join("》《", updatedCollections)}》";
        }

        var preview = string.Join("》《", updatedCollections.Take(3));
        return $"检测到 {updatedCollections.Count} 个曲包内容更新：《{preview}》等";
    }

    private async Task LoadCategoriesAsync(List<DesignerCategory> collections)
    {
        Categories.Clear();
        PersonalRepositoryCategories.Clear();
        CommunityCategories.Clear();

        foreach (var config in AlbumCollectionService.CommunityConfigs)
        {
            CommunityCategories.Add(new CommunityCategoryItemViewModel(config.Name, config.RepoUrl));
        }

        foreach (var category in BuildDisplayCollections(collections))
        {
            var item = new DesignerCategoryItemViewModel(category);
            if (AlbumCollectionService.IsPersonalRepositoryName(category.Name))
            {
                PersonalRepositoryCategories.Add(item);
            }
            else
            {
                Categories.Add(item);
            }
        }

        ReorderPersonalRepositoryCategories();
        UpdateSections();

        _allCategoriesBackup.Clear();
        _allCategoriesBackup.AddRange(Categories);
        _allPersonalRepositoryCategoriesBackup.Clear();
        _allPersonalRepositoryCategoriesBackup.AddRange(PersonalRepositoryCategories);
        _allCommunityCategoriesBackup.Clear();
        _allCommunityCategoriesBackup.AddRange(CommunityCategories);


        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            await SearchAndFilterAsync(SearchText);
            return;
        }
        await EnsureCategoryCoversLoadedAsync(Categories.Take(12));
        await EnsureCategoryCoversLoadedAsync(PersonalRepositoryCategories.Take(3));
        await EnsureCommunityCoversLoadedAsync(CommunityCategories.Take(3));
    }

    private static List<DesignerCategory> BuildDisplayCollections(IEnumerable<DesignerCategory> collections)
    {
        var source = collections.ToList();
        var tEdgeoolChildren = source
            .Where(c => AlbumCollectionService.IsTEdgeoolChildCategoryName(c.Name))
            .OrderBy(GetTEdgeoolChildSortIndex)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (tEdgeoolChildren.Count == 0)
            return source;

        var displayCollections = source
            .Where(c => !AlbumCollectionService.IsTEdgeoolChildCategoryName(c.Name) &&
                        !AlbumCollectionService.IsTEdgeoolGroupName(c.Name))
            .ToList();

        displayCollections.Add(new DesignerCategory
        {
            Name = AlbumCollectionService.TEdgeoolGroupName,
            Description = AlbumCollectionService.TEdgeoolDescription,
            SubCategories = tEdgeoolChildren
        });

        return displayCollections
            .OrderBy(c => AlbumCollectionService.IsTEdgeoolGroupName(c.Name) ? 0 : 1)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int GetTEdgeoolChildSortIndex(DesignerCategory category)
        => category.Name != null && _tEdgeoolChildOrderMap.TryGetValue(AlbumCollectionService.NormalizeTEdgeoolName(category.Name), out var index)
            ? index
            : int.MaxValue;

    private void ReorderPersonalRepositoryCategories()
    {
        var orderedItems = PersonalRepositoryCategories
            .OrderBy(GetPersonalRepositorySortIndex)
            .ThenBy(x => x.Category.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        PersonalRepositoryCategories.Clear();
        foreach (var item in orderedItems)
        {
            PersonalRepositoryCategories.Add(item);
        }
    }

    private static int GetPersonalRepositorySortIndex(DesignerCategoryItemViewModel item)
    {
        if (item.Category?.Name != null &&
            _personalRepositoryOrderMap.TryGetValue(item.Category.Name, out var index))
        {
            return index;
        }

        return int.MaxValue;
    }

    private void Log(string msg) => RuntimeLog.Write("AlbumCollectionVM", msg);

    public void ReleaseResources()
    {
        foreach (var item in _allCategoriesBackup)
            item.ReleaseResources();

        foreach (var item in _allPersonalRepositoryCategoriesBackup)
            item.ReleaseResources();

        foreach (var item in _allCommunityCategoriesBackup)
            item.ReleaseResources();

        foreach (var item in _matchingCharts)
            item.CoverImage = null;
        
        _allSearchItemsBackup.Clear();
        _matchingCharts.Clear();
        _loadedPages.Clear();
        CurrentPage = 1;
        TotalPages = 1;

        Categories.Clear();
        PersonalRepositoryCategories.Clear();
        CommunityCategories.Clear();
        _allCategoriesBackup.Clear();
        _allPersonalRepositoryCategoriesBackup.Clear();
        _allCommunityCategoriesBackup.Clear();
        SearchResults.Clear();
        OnPropertyChanged(nameof(HasSearchResults));
        IsSearching = false;
        SelectedSection = 0;
        UpdateSections();
        ClearSearch();
        _chartDownloadViewModel.PropertyChanged -= OnDownloadViewModelPropertyChanged;
        _isDownloadViewModelSubscribed = false;
        _isInitialized = false;
        IsLoading = false;
        ScrollOffset = 0; // 同时也重置位置缓存
        RuntimeLog.Write("AlbumCollectionVM", "Released album collection folder and scroll position cache.");
    }

    [RelayCommand]
    private async Task OpenCategoryAsync(DesignerCategoryItemViewModel item)
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop && desktop.MainWindow?.DataContext is MainWindowViewModel mainVm)
        {
            Ioc.Default.GetRequiredService<ChartDownloadViewModel>().StopPlayback();
            var detailVm = Ioc.Default.GetRequiredService<AlbumDetailViewModel>();
            detailVm.PrepareForNavigation(item.Category, string.Empty);
            mainVm.CurrentPage = detailVm;
            // 不传递 SearchText，避免用户搜索“整合包名称”进入后，因为谱面不包含该名称而导致列表为空
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = detailVm.InitializeAsync(item.Category, string.Empty));
        }

        await Task.CompletedTask;
    }

    [RelayCommand]
    private async Task OpenCommunityCategoryAsync(CommunityCategoryItemViewModel item)
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop &&
            desktop.MainWindow?.DataContext is MainWindowViewModel mainVm)
        {
            Ioc.Default.GetRequiredService<ChartDownloadViewModel>().StopPlayback();
            var detailVm = Ioc.Default.GetRequiredService<CommunityCategoryDetailViewModel>();
            detailVm.PrepareForNavigation(item.Name, item.RepoUrl);
            mainVm.CurrentPage = detailVm;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = detailVm.InitializeAsync(item.Name, item.RepoUrl));
        }

        await Task.CompletedTask;
    }

    [RelayCommand]
    private async Task OpenSearchResultCategoryAsync(MdmcChart chart)
    {
        if (chart == null || string.IsNullOrWhiteSpace(chart.SourceCategoryName))
            return;

        if (chart.IsCommunitySource)
        {
            var targetCommunityCategory = _allCommunityCategoriesBackup
                .FirstOrDefault(x => string.Equals(x.Name, chart.SourceCategoryName, StringComparison.OrdinalIgnoreCase));

            if (targetCommunityCategory != null)
            {
                await OpenCommunityCategoryAsync(targetCommunityCategory);
            }

            return;
        }

        var targetCategory = _allCategoriesBackup
            .Concat(_allPersonalRepositoryCategoriesBackup)
            .FirstOrDefault(x => string.Equals(x.Category.Name, chart.SourceCategoryName, StringComparison.OrdinalIgnoreCase));

        if (targetCategory == null)
        {
            targetCategory = _allCategoriesBackup
                .Concat(_allPersonalRepositoryCategoriesBackup)
                .SelectMany(x => x.Category.SubCategories.Select(child => new DesignerCategoryItemViewModel(child)))
                .FirstOrDefault(x => string.Equals(x.Category.Name, chart.SourceCategoryName, StringComparison.OrdinalIgnoreCase));
        }

        if (targetCategory == null)
            return;

        await OpenCategoryAsync(targetCategory);
    }

    [RelayCommand]
    private async Task GoBackAsync()
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop && desktop.MainWindow?.DataContext is MainWindowViewModel mainVm)
        {
            ReleaseResources();
            await mainVm.NavigateToChartDownloadCommand.ExecuteAsync(null);
        }
    }

    private static List<MdmcSheet> ExtractDifficultySheets(DesignerChart chart)
    {
        var labels = new List<string>();
        if (chart.Difficulties != null && chart.Difficulties.Count > 0)
        {
            foreach (var d in chart.Difficulties)
            {
                if (!string.IsNullOrEmpty(d))
                {
                    labels.AddRange(d.Split(new char[] { ',', '，', ' ', '/', '、' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                     .Where(x => !string.IsNullOrWhiteSpace(x)));
                }
            }
        }

        if (labels.Count == 0 && !string.IsNullOrWhiteSpace(chart.DownloadUrl))
        {
            var urlDecoded = System.Net.WebUtility.UrlDecode(chart.DownloadUrl);
            var match = System.Text.RegularExpressions.Regex.Match(
                urlDecoded,
                @"\[Lv\.(.*?)\]",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (match.Success)
            {
                labels.AddRange(match.Groups[1].Value
                    .Split(new char[] { ',', '，', ' ', '/', '、' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
            }
        }
        
        if (labels.Count == 0)
            labels.Add("?");
            
        return labels.Select(l => new MdmcSheet { Difficulty = l }).ToList();
    }
}
