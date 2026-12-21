using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Services;
using MdModManager.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace MdModManager.ViewModels;

public partial class AccountViewModel : ObservableObject
{
    [ObservableProperty]
    private string _nickname = IsEn ? "Not Logged In" : "未登录";

    [ObservableProperty]
    private string _uid = "-";

    private static bool IsEn => I18nService.Instance.CurrentLanguage == "en-US";

    public string WebCaption => IsEn ? "musedash.moe · RL" : "musedash.moe · 定级";
    public string GameCaption => IsEn ? "In-game B50" : "游戏内 B50";
    public string GoldSHint => IsEn
        ? "Gold S count from BetterMD’s B50 header. If missing, update BetterMD, enter song selection and refresh here."
        : "来自 BetterMD 的 B50 页头。若显示「—」，请更新 BetterMD，进入游戏选曲界面后在此刷新。";
    public string WebHint => IsEn
        ? "Relative Level from musedash.moe, based on ranked scores."
        : "musedash.moe 根据上榜成绩计算的相对定级（RL）。";
    public string GameHint => IsEn
        ? "BetterMD’s last recorded B50 for this UID. It uses local bests, chart constants and your exclusions."
        : "BetterMD 按游戏内最高成绩、谱面定数和排除项计算。显示此 UID 最近记录的总分，未记录单曲明细。";
    public string RecordsTitle => IsEn ? "Ranked plays" : "上榜记录";
    public string NoScores => IsEn ? "No ranked plays on musedash.moe yet" : "musedash.moe 暂无上榜记录";
    public string DifficultyLabel => IsEn ? "Difficulty" : "难度";
    public string RankLabel => IsEn ? "Rank" : "排名";
    public string ScoreLabel => IsEn ? "Score" : "分数";
    public string AccuracyLabel => IsEn ? "Accuracy" : "准确率";
    public string SongLabel => IsEn ? "Song" : "曲目";

    [ObservableProperty] private string _relativeLevel = "—";
    [ObservableProperty] private string _gameB50 = "—";
    [ObservableProperty] private string _webDetail = "Relative Level";
    [ObservableProperty] private string _gameDetail = "BetterMD";
    [ObservableProperty] private string _recordsCount = "—";
    [ObservableProperty] private string _perfectsCount = "—";
    [ObservableProperty] private string _averageAccuracy = "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecords))]
    private bool _isLoggedIn = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveManualUid))]
    [NotifyCanExecuteChangedFor(nameof(SaveManualUidCommand))]
    private bool _isLoading = true;

    [ObservableProperty]
    private string _statusMessage = IsEn ? "Reading Account Info..." : "正在读取账号信息...";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveManualUid))]
    [NotifyCanExecuteChangedFor(nameof(SaveManualUidCommand))]
    private string _manualUidText = MuseDashAccountService.GetManualMuseDashUid();

    [ObservableProperty]
    private bool _isManualUidInputVisible;

    [ObservableProperty]
    private bool _isUsingManualUid;

    public bool CanSaveManualUid => !IsLoading && MuseDashAccountService.IsValidManualUid(ManualUidText);

    // 排序方式: 0=默认, 1=排名最高, 2=准确率最高, 3=最难
    [ObservableProperty]
    private int _sortMode = 0;

    [ObservableProperty]
    private string _sortLabel = IsEn ? "Default Sort" : "默认排序";

    // 搜索相关
    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    private string _searchStatus = "";

    [ObservableProperty]
    private bool _hasSearchResults = false;

    // 搜索结果匹配索引列表
    private readonly List<int> _searchMatchIndices = new();
    private int _currentSearchIndex = -1;

    // 当搜索有结果时，触发滚动到指定项的事件
    public event Action<int>? ScrollToItemRequested;

    partial void OnSearchTextChanged(string value)
    {
        // 输入清空时移除搜索高亮。
        if (string.IsNullOrWhiteSpace(value))
        {
            ClearSearchState();
        }
    }

    private readonly List<PlayerSongRecord> _allRecentPlays = new();

    // ListBox 只创建可见行，搜索和排序始终针对完整列表。
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecords))]
    private List<PlayerSongRecord> _recentPlays = new();

    public bool HasRecords => IsLoggedIn && RecentPlays.Count > 0;

    public void Cleanup() => ClearSearchState();

    [RelayCommand]
    private void CycleSortMode()
    {
        SortMode = (SortMode + 1) % 4;
        ApplySortAndReload();
    }

    // 应用排序并刷新列表
    private void ApplySortAndReload()
    {
        ClearSearchState();
        SortLabel = SortMode switch
        {
            1 => IsEn ? "Rank" : "排名排序",
            2 => IsEn ? "Accuracy" : "准确率排序",
            3 => IsEn ? "Difficulty" : "难度排序",
            _ => IsEn ? "Default sort" : "默认排序"
        };
        var sorted = SortMode switch
        {
            1 => _allRecentPlays.OrderBy(r => r.RawRank).ToList(),
            2 => _allRecentPlays.OrderByDescending(r => r.RawAccuracy).ToList(),
            3 => _allRecentPlays.OrderByDescending(r => r.RawDifficulty).ToList(),
            _ => _allRecentPlays.ToList()
        };
        for (var i = 0; i < sorted.Count; i++)
            sorted[i].DisplayIndex = i + 1;
        RecentPlays = sorted;
        if (SearchText.Trim().Length > 0) SearchConfirm();
        else if (RecentPlays.Count > 0) ScrollToItemRequested?.Invoke(0);
    }

    [RelayCommand]
    private void SearchConfirm()
    {
        if (string.IsNullOrWhiteSpace(SearchText))
        {
            ClearSearchState();
            return;
        }

        var keyword = SearchText.Trim();

        ClearSearchState();

        for (int i = 0; i < RecentPlays.Count; i++)
        {
            var r = RecentPlays[i];
            if (r.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                r.Author.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                _searchMatchIndices.Add(i);
                r.IsSearchMatch = true;
            }
        }

        if (_searchMatchIndices.Count == 0)
        {
            SearchStatus = IsEn ? "No Results" : "无结果";
            HasSearchResults = false;
            _currentSearchIndex = -1;
            return;
        }

        HasSearchResults = true;
        _currentSearchIndex = 0;
        JumpToCurrentMatch();
    }

    [RelayCommand]
    private void SearchPrev()
    {
        if (_searchMatchIndices.Count == 0) return;
        _currentSearchIndex--;
        if (_currentSearchIndex < 0) _currentSearchIndex = _searchMatchIndices.Count - 1;
        JumpToCurrentMatch();
    }

    [RelayCommand]
    private void SearchNext()
    {
        if (_searchMatchIndices.Count == 0) return;
        _currentSearchIndex++;
        if (_currentSearchIndex >= _searchMatchIndices.Count) _currentSearchIndex = 0;
        JumpToCurrentMatch();
    }

    private void JumpToCurrentMatch()
    {
        if (_currentSearchIndex < 0 || _currentSearchIndex >= _searchMatchIndices.Count) return;

        int itemIndex = _searchMatchIndices[_currentSearchIndex];
        SearchStatus = $"{_currentSearchIndex + 1}/{_searchMatchIndices.Count}";
        ScrollToItemRequested?.Invoke(itemIndex);
    }

    private void ClearSearchState()
    {
        // 清除所有高亮标记
        foreach (var idx in _searchMatchIndices)
            if (idx < RecentPlays.Count) RecentPlays[idx].IsSearchMatch = false;
        _searchMatchIndices.Clear();
        _currentSearchIndex = -1;
        SearchStatus = "";
        HasSearchResults = false;
    }

    private static string ShortDate(DateTime date) =>
        date.ToString(date.Year == DateTime.Now.Year ? "MM-dd HH:mm" : "yyyy-MM-dd");

    public async Task InitializeAsync()
    {
        IsLoading = true;
        IsLoggedIn = false;
        StatusMessage = IsEn ? "Syncing data…" : "正在同步数据…";
        SearchText = "";
        ClearSearchState();
        _allRecentPlays.Clear();
        RecentPlays = [];
        RelativeLevel = GameB50 = RecordsCount = PerfectsCount = AverageAccuracy = "—";
        WebDetail = "Relative Level";
        GameDetail = "BetterMD";

        var info = await Task.Run(MuseDashAccountService.ReadAccountInfo);
        IsUsingManualUid = info?.IsManual == true;
        IsManualUidInputVisible = info == null || IsUsingManualUid;
        if (info?.Uid is not { Length: > 0 } uid)
        {
            Nickname = IsEn ? "Not logged in" : "未登录";
            StatusMessage = IsEn ? "Sign in to Muse Dash or enter your UID." : "请登录 Muse Dash 或手动输入 UID。";
            IsLoading = false;
            return;
        }

        Uid = uid;
        if (info.IsManual) ManualUidText = uid;
        Nickname = info.Nickname ?? (IsEn ? "Muse Dash player" : "Muse Dash 玩家");
        if (MuseDashAccountService.CachedAccountInfo?.Uid is { } cachedUid && cachedUid != uid)
            MuseDashAccountService.InvalidateCache();
        MuseDashAccountService.StartPrefetch();

        // 在线查询较慢时也能先查看本地定级。
        var game = await MuseDashAccountService.ReadGameB50Async(uid);
        PerfectsCount = game.GoldS?.ToString() ?? "—";
        if (game.Total is double total && game.RecordedAt is { } recordedAt)
        {
            GameB50 = Math.Round(total, 3, MidpointRounding.AwayFromZero).ToString("F3");
            GameDetail = $"BetterMD  ·  {ShortDate(recordedAt)}";
        }
        else if (game.ReadFailed)
            GameDetail = IsEn ? "Cannot read BetterMD history" : "无法读取 BetterMD 记录";
        else
            GameDetail = IsEn ? "No BetterMD record for this UID" : "BetterMD 暂无此账号的记录";

        await MuseDashAccountService.WaitForPrefetchAsync();
        IsLoading = false;
        if (MuseDashAccountService.CachedAccountInfo?.Uid != uid ||
            MuseDashAccountService.CachedProfile is not { } profile)
        {
            WebDetail = IsEn ? "Data unavailable" : "暂无在线数据";
            StatusMessage = IsEn ? "Could not sync with musedash.moe. Try refreshing." : "musedash.moe 同步失败，请刷新重试。";
            return;
        }

        IsLoggedIn = true;
        if (!string.IsNullOrWhiteSpace(profile.Nickname)) Nickname = profile.Nickname;
        RelativeLevel = profile.RelativeLevel?.ToString("F3") ?? "—";
        if (profile.UpdatedAt is { } updated)
            WebDetail = (IsEn ? "Updated  " : "更新于  ") + ShortDate(updated);
        RecordsCount = profile.RecordsCount.ToString();
        AverageAccuracy = profile.RecordsCount == 0 ? "—" : $"{profile.AverageAccuracy:0.00}%";
        StatusMessage = info.IsManual
            ? (IsEn ? "Synced with manual UID" : "已通过手动 UID 同步")
            : (IsEn ? "Account synced" : "账号已同步");

        _allRecentPlays.AddRange(profile.RecentPlays);
        SortMode = 0;
        ApplySortAndReload();
    }

    [RelayCommand]
    private async Task Refresh()
    {
        MuseDashAccountService.InvalidateCache();
        await InitializeAsync();
    }

    [RelayCommand(CanExecute = nameof(CanSaveManualUid))]
    private async Task SaveManualUidAsync()
    {
        IsLoading = true;
        StatusMessage = IsEn ? "Saving UID…" : "正在保存 UID…";
        try
        {
            await MuseDashAccountService.SaveManualMuseDashUidAsync(ManualUidText.Trim());
            await InitializeAsync();
        }
        catch (Exception ex)
        {
            StatusMessage = IsEn ? $"Could not save UID: {ex.Message}" : $"保存 UID 失败：{ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }
}
