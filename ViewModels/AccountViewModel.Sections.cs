using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Services;

namespace MdModManager.ViewModels;

public partial class AccountViewModel
{
    private readonly IConfigService _config;
    private bool _moeStarted;
    private int _revision;
    public AccountViewModel(IConfigService config) => _config = config;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProfile), nameof(IsAssets), nameof(IsFavorites), nameof(IsMoe), nameof(IsB50), nameof(IsCareer), nameof(AccountActive))]
    private string _section = "Profile";
    public bool AccountActive => Section != "Inbox";
    private SocialViewModel? _social;
    private string _previousSection = "Profile";

    internal void OpenSocial(SocialViewModel social, string tab, CreatorViewModel? owner)
    {
        _social?.Close();
        social.Show(tab, owner);
        if (!social.Open) return;
        _social = social;
        _previousSection = Section;
        social.Closed += ReturnFromSocial;
        if (tab == "inbox") Section = "Inbox";
    }

    private void ReturnFromSocial()
    {
        if (_social == null) return;
        _social.Closed -= ReturnFromSocial;
        _social = null;
        Section = _previousSection;
        if (IsProfile && Creator == null) _ = SelectSectionAsync("Profile");
        if (IsB50 && _revision == 0) _ = InitializeAsync();
    }
    public bool IsProfile => Section == "Profile";
    public bool IsAssets => Section == "Assets";
    public bool IsFavorites => Section == "Favorites";
    [ObservableProperty] private TimingZoneViewModel? _favorites;
    partial void OnSectionChanged(string value) =>
        Favorites = value == "Favorites" ? Ioc.Default.GetRequiredService<TimingZoneViewModel>().CreateFavorites() : null;
    public bool IsMoe => Section == "Moe";
    public bool IsB50 => Section == "B50";
    public bool IsCareer => Section == "Career";
    [ObservableProperty] private CreatorViewModel? _creator;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SelectSectionAsync(string section)
    {
        _social?.Close();
        if (section == Section && (Creator != null || IsFavorites || IsB50 || IsCareer || IsMoe))
        {
            await ReloadSectionAsync();
            return;
        }
        Section = section;
        if (IsProfile || IsAssets)
        {
            bool first = Creator == null;
            Creator ??= new CreatorViewModel();
            Creator.Managing = IsAssets;
            if (first) await Creator.StartAsync();
            else await Creator.ReloadAsync(refresh:false);
        }
        else if (IsMoe && (!_moeStarted || (!IsLoading && !IsLoggedIn)))
        {
            if (_moeStarted) MuseDashAccountService.InvalidateCache();
            _moeStarted = true;
            await LoadMoeAsync();
        }
        else if (IsCareer) await RefreshCareerAsync();
        else if (IsB50 && !ReadingB50) await InitializeAsync();
    }

    private LocalB50 _snapshot = new(new(), []);
    private string? _missingSource;
    private RatedSong[] _suggestions = [];
    [ObservableProperty] private bool _readingB50;
    [ObservableProperty] private string _b50Message = "";
    [ObservableProperty] private string _b50Search = "";
    [ObservableProperty] private List<CompletionGroup> _levels = [];
    [ObservableProperty] private CompletionGroup? _selectedLevel;
    [ObservableProperty] private List<RatedSong> _songs = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMine), nameof(IsGain), nameof(IsProgress), nameof(IsExcluded))]
    private string _mode = "Mine";
    public bool IsMine => Mode == "Mine";
    public bool IsGain => Mode == "Gain";
    public bool IsProgress => Mode == "Progress";
    public bool IsExcluded => Mode == "Excluded";

    [RelayCommand]
    private void SelectMode(string mode) => Mode = mode;
    partial void OnModeChanged(string value) => FilterSongs();
    partial void OnB50SearchChanged(string value) => FilterSongs();
    partial void OnSelectedLevelChanged(CompletionGroup? value) => FilterSongs();

    [RelayCommand]
    private Task ReloadSectionAsync() => Section switch
    {
        "B50" when !ReadingB50 => InitializeAsync(),
        "Moe" when !IsLoading => Refresh(),
        "Career" => RefreshCareerAsync(),
        "Favorites" when Favorites != null => Favorites.RefreshCommand.ExecuteAsync(null),
        "Assets" or "Profile" when Creator != null => Creator.ReloadAsync(),
        _ => Task.CompletedTask
    };

    public async Task InitializeAsync()
    {
        var revision = ++_revision;
        ReadingB50 = true;
        var path = _config.Config.GamePath;
        var uid = MuseDashAccountService.ReadAccountInfo()?.Uid;
        LocalB50 result;
        try
        {
            result = await Task.Run(() => LocalB50.ReadAsync(path, uid ?? ""));
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("B50", ex.GetType().Name);
            result = new(new(ReadFailed: true), []);
        }
        if (revision != _revision) return;
        ReadingB50 = false;
        _missingSource = string.IsNullOrWhiteSpace(path)
            ? (IsEn ? "Set your game folder in Settings first." : "请先在设置中选择游戏目录。")
            : string.IsNullOrWhiteSpace(uid)
                ? (IsEn ? "Sign in to Muse Dash or enter your UID on the Moe page." : "请登录游戏，或在 Moe评分 中填写游戏 UID。")
                : null;
        _snapshot = result;
        _suggestions = result.Suggestions();
        var summary = result.Summary;
        GameB50 = summary.Total is double total
            ? Math.Round(total, 3, MidpointRounding.AwayFromZero).ToString("F3") : "—";
        PerfectsCount = summary.GoldS?.ToString() ?? "—";
        GameDetail = summary.RecordedAt is { } at ? $"BetterMD    ·    {at:yyyy-MM-dd HH:mm}" : "BetterMD";
        var previous = SelectedLevel?.Level;
        Levels = result.All.GroupBy(x => x.Level).OrderByDescending(g => g.Key)
            .Select(g => new CompletionGroup(g.Key, g.Count(x => x.Gold), g.Count())).ToList();
        SelectedLevel = Levels.FirstOrDefault(x => x.Level == previous) ?? Levels.FirstOrDefault();
        FilterSongs();
    }

    [RelayCommand]
    private void FilterSongs()
    {
        if (_snapshot.All.Length == 0)
        {
            Songs = [];
            B50Message = _missingSource ?? (_snapshot.Summary.ReadFailed
                ? (IsEn ? "Cannot read the local B50 snapshot. Refresh after entering song selection." : "无法读取本地快照，请进入游戏选曲界面后刷新。")
                : (IsEn ? "Update BetterMD and enter song selection, then refresh for chart details." : "暂无逐曲快照。请更新 BetterMD，进入游戏选曲界面后再刷新。"));
            return;
        }
        IEnumerable<RatedSong> source = Mode switch
        {
            "Gain" => _suggestions,
            "Progress" => _snapshot.All.Where(x => x.Level == SelectedLevel?.Level)
                .OrderByDescending(x => x.Constant).ThenBy(x => x.Song),
            "Excluded" => _snapshot.All.Where(x => x.Excluded).OrderByDescending(x => x.Rate),
            _ => _snapshot.All.Where(x => !x.Excluded && x.Rank is > 0 and <= 100).OrderBy(x => x.Rank)
        };
        var key = B50Search.Trim();
        Songs = source.Where(x => Contains(x.Song, key) || Contains(x.Uid, key)).ToList();
        B50Message = key.Length > 0 ? NoResults :
            IsExcluded ? (IsEn ? "No excluded charts." : "暂无排除的谱面。") :
            IsGain ? (IsEn ? "No suggestions yet." : "暂无可上分的谱面。") :
            (IsEn ? "No charts here." : "暂无谱面。");
    }

    private List<LocalMatch> _allMatches = [];
    [ObservableProperty] private List<LocalMatch> _matches = [];
    [ObservableProperty] private LocalMatch? _selectedMatch;
    [ObservableProperty] private int _wins;
    [ObservableProperty] private bool _readingCareer;
    [ObservableProperty] private string _careerSearch = "";
    [ObservableProperty] private string _careerMessage = "";
    partial void OnCareerSearchChanged(string value) => FilterMatches();

    private async Task RefreshCareerAsync()
    {
        if (ReadingCareer) return;
        ReadingCareer = true;
        var path = _config.Config.GamePath;
        try
        {
            _allMatches = await Task.Run(() => LocalCareer.Read(path));
            FilterMatches();
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("Career", ex.GetType().Name);
            _allMatches = [];
            FilterMatches();
            CareerMessage = IsEn ? "Cannot read local matches." : "无法读取本地战绩。";
        }
        finally { ReadingCareer = false; }
    }

    [RelayCommand]
    private void FilterMatches()
    {
        var key = CareerSearch.Trim();
        var selection = SelectedMatch;
        Matches = _allMatches.Where(x => Contains(x.Song, key) || Contains(x.Room, key)
            || x.Players.Any(p => Contains(p.Name, key))).ToList();
        SelectedMatch = Matches.FirstOrDefault(x => x == selection) ?? Matches.FirstOrDefault();
        Wins = Matches.Count(x => x.First);
        CareerMessage = _allMatches.Count == 0
            ? (IsEn ? "No local BetterMD matches yet." : "暂无 BetterMD 本地联机战绩。") : NoResults;
    }

    private static bool Contains(string? value, string key) =>
        value?.Contains(key, StringComparison.OrdinalIgnoreCase) == true;
    private static string NoResults => IsEn ? "No matches found." : "没有找到匹配的记录。";
}
