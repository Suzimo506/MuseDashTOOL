using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;

namespace MdModManager.ViewModels;

public sealed record HomeStory(string Title, string Content, int Scene, string? Url, string? ImageUrl = null)
{
    private static Uri? WebUri(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" && uri.Host.Length > 0 && uri.UserInfo.Length == 0
        ? uri : null;

    public Uri? Link { get; } = WebUri(Url);
    public string? RemoteImage { get; } = WebUri(ImageUrl)?.AbsoluteUri;
    public bool HasLink => Link != null;
    public bool IsLaunch => Scene == 0;
}

public partial class WelcomeViewModel : ViewModelBase
{
    private readonly INewsService? _newsService = Ioc.Default.GetService<INewsService>();
    private IReadOnlyList<NoticeInfo> _announcements = [];
    private List<HomeStory> _stories = [];
    private int _position;
    private string? _newsImageUrl;
    private int _newsScene = 7;

    [ObservableProperty] private string _greetingText = I18nService.Instance["Str_383"];
    public string SubtitleText => I18nService.Instance["Str_382"];

    [ObservableProperty] private string _newsTitle = "";
    [ObservableProperty] private string _newsContent = "";
    [ObservableProperty] private string _newsUrl = "";
    [ObservableProperty] private bool _hasNews;

    [ObservableProperty] private string _gamePath = "—";
    [ObservableProperty] private string _melonLoaderVersion = "—";
    [ObservableProperty] private string _totalMods = "—";
    [ObservableProperty] private string _modSummary = "";
    [ObservableProperty] private string _totalCharts = "—";

    public HomeStory? CurrentStory => _stories.Count == 0 ? null : _stories[_position];
    public bool HasStories => _stories.Count > 0;
    public bool CanRotate => _stories.Count > 1;

    internal void SetAnnouncements(IReadOnlyList<NoticeInfo> notices)
    {
        _announcements = notices;
        RefreshStories();
    }

    partial void OnHasNewsChanged(bool value) => RefreshStories(first: true);

    private void RefreshStories(bool first = false)
    {
        var previous = CurrentStory;
        int[] scenes = [8, 12, 6, 2];
        var entries = new List<HomeStory>();
        if (HasNews && !string.IsNullOrWhiteSpace(NewsTitle))
            entries.Add(new(NewsTitle, NewsContent, _newsScene, NewsUrl, _newsImageUrl));
        int i = 0;
        foreach (var notice in _announcements)
            entries.Add(new(notice.DisplayTitle, notice.DisplayContent, scenes[i++ % scenes.Length], notice.Url, notice.ImageUrl));

        _stories = entries;
        _position = first || previous == null ? 0 : Math.Max(0, entries.IndexOf(previous));
        OnPropertyChanged(nameof(HasStories));
        OnPropertyChanged(nameof(CanRotate));
        OnPropertyChanged(nameof(CurrentStory));
    }

    internal void AdvanceStory(bool previous)
    {
        if (!CanRotate) return;
        _position = (_position + (previous ? _stories.Count - 1 : 1)) % _stories.Count;
        OnPropertyChanged(nameof(CurrentStory));
    }

    public Task InitializeAsync()
    {
        UpdateGreeting();
        _ = LoadNewsAsync();
        _ = RefreshStatusCommand.ExecuteAsync(null);
        return Task.CompletedTask;
    }

    [RelayCommand]
    private async Task RefreshStatusAsync()
    {
        var path = Ioc.Default.GetService<IConfigService>()?.Config.GamePath;
        var paths = Ioc.Default.GetService<IGamePathService>();
        var language = I18nService.Instance;
        GamePath = string.IsNullOrWhiteSpace(path) ? language["Home_NoGame"] : path;
        if (string.IsNullOrWhiteSpace(path) || paths == null || !await Task.Run(() => paths.IsValidGamePath(path)))
        {
            MelonLoaderVersion = TotalMods = TotalCharts = "—";
            ModSummary = "";
            return;
        }

        var stats = await Task.Run(() =>
        {
            var version = MelonLoaderService.ReadVersion(path);
            int? enabled = null, disabled = null, charts = null;
            try
            {
                var mods = Path.Combine(path, "Mods");
                enabled = Directory.Exists(mods) ? Directory.EnumerateFiles(mods, "*.dll").Count() : 0;
                disabled = Directory.Exists(mods) ? Directory.EnumerateFiles(mods, "*.disabled").Count() : 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                RuntimeLog.Write("Home", $"读取模组数量失败：{ex.GetType().Name}");
            }
            try
            {
                var albums = Path.Combine(path, "Custom_Albums");
                charts = Directory.Exists(albums) ? Directory.EnumerateFiles(albums, "*.mdm", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                }).Count() : 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                RuntimeLog.Write("Home", $"读取谱面数量失败：{ex.GetType().Name}");
            }
            return (version, enabled, disabled, charts);
        });
        MelonLoaderVersion = stats.version ?? language["Str_388"];
        TotalMods = (stats.enabled + stats.disabled)?.ToString() ?? "—";
        ModSummary = stats.enabled.HasValue && stats.disabled.HasValue
            ? string.Format(language["Home_ModSummary"], stats.enabled, stats.disabled) : "";
        TotalCharts = stats.charts?.ToString("N0") ?? "—";
    }

    // 根据系统时间设置问候语
    private void UpdateGreeting()
    {
        var hour = DateTime.Now.Hour;
        var timeGreeting = hour switch
        {
            >= 5 and < 12 => Services.I18nService.Instance["Str_384"],
            >= 12 and < 14 => Services.I18nService.Instance["Str_385"],
            >= 14 and < 18 => Services.I18nService.Instance["Str_386"],
            _ => Services.I18nService.Instance["Str_387"]
        };

        var separator = Services.I18nService.Instance.CurrentLanguage == "en-US" ? ", " : "，";
        // 尝试从注册表读取 Steam 用户名
        try
        {
            var steamName = Microsoft.Win32.Registry.CurrentUser
                .OpenSubKey(@"Software\Valve\Steam")
                ?.GetValue("LastGameNameUsed") as string;
            if (!string.IsNullOrEmpty(steamName))
            {
                var bytes = System.Text.Encoding.GetEncoding(0).GetBytes(steamName);
                steamName = System.Text.Encoding.UTF8.GetString(bytes);
                GreetingText = $"{timeGreeting}{separator}{steamName}";
                return;
            }
        }
        catch
        {
            // 注册表读取失败则回退
        }

        GreetingText = $"{timeGreeting}{separator}{Services.I18nService.Instance["Str_383"]}";
    }

    private const string LaunchImageHash = "2c647e1df20daab16f3bd0a9d25c102ef62797af6ec4a1a3a211f3dd8d1f4079";

    // 异步加载新闻
    private async Task LoadNewsAsync()
    {
        if (_newsService == null) return;

        try
        {
            var news = await _newsService.GetLatestNewsAsync();
            if (news != null && !string.IsNullOrWhiteSpace(news.Title))
            {
                NewsTitle = news.DisplayTitle;
                NewsContent = news.DisplayContent;
                NewsUrl = news.Url;
                _newsScene = news.Revision < 0 || news.ImageSha == LaunchImageHash ? 0 : 7;
                // The bundled launch art is the full-size CDN image. Avoid replacing it with a thumbnail.
                _newsImageUrl = _newsScene == 0 ? null : news.ImageUrl;
                if (HasNews) RefreshStories(first: true);
                else HasNews = true;
            }
        }
        catch
        {
            // 新闻加载失败不影响主流程
        }
    }
}
