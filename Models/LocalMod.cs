using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.IO;

namespace MdModManager.Models;

/// <summary>本地 Mods 文件夹中的单个 Mod 状态</summary>
public partial class LocalMod : ObservableObject
{
    internal bool ConflictsWithBetterMd { get; set; }

    [ObservableProperty]
    private string _name = "";

    [ObservableProperty]
    private string _version = "";

    [ObservableProperty]
    private string _author = "";

    [ObservableProperty]
    private string _filePath = "";

    [ObservableProperty]
    private bool _isDisabled;

    /// <summary>游戏运行中导入、暂存在 Mods_Staging 文件夹的 Mod（重启游戏后生效）</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLatest))]
    private bool _isStaged;

    /// <summary>游戏运行中请求删除、将在游戏关闭后自动删除（UI 显示红色加粗名字）</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNormalName))]
    [NotifyPropertyChangedFor(nameof(ShowHighlightedName))]
    private bool _isPendingDelete;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNormalName))]
    [NotifyPropertyChangedFor(nameof(ShowHighlightedName))]
    private bool _isHighlighted;

    public bool ShowNormalName => !IsPendingDelete && !IsHighlighted;
    public bool ShowHighlightedName => !IsPendingDelete && IsHighlighted;

    /// <summary>展开时显示的 Mod 描述文本。优先用 RemoteInfo.Description，若为空显示"暂无信息"。</summary>
    [ObservableProperty]
    private string _description = "";

    /// <summary>是否正在加载 GitHub 描述</summary>
    [ObservableProperty]
    private bool _isLoadingDescription;

    // 是否正在下载
    [ObservableProperty]
    private bool _isDownloading;

    /// <summary>原始英文描述缓存</summary>
    private string _originalDescription = "";
    
    /// <summary>已翻译的中文描述缓存</summary>
    private string _translatedDescription = "";

    // Search the catalog before expansion, without requesting a GitHub description or translation.
    internal bool MatchesDescription(string query, bool fuzzy)
    {
        var original = RemoteInfo?.Description;
        if (string.IsNullOrWhiteSpace(original)) original = _originalDescription;
        return (original != "暂无信息" && Helpers.SearchHelper.IsMatch(original, query, fuzzy)) ||
               Helpers.SearchHelper.IsMatch(_translatedDescription, query, fuzzy);
    }

    /// <summary>展开/折叠命令</summary>
    [RelayCommand]
    private void ToggleExpand()
    {
        IsExpanded = !IsExpanded;
        if (IsExpanded)
        {
            _ = UpdateDescriptionAsync();
        }
    }

    public void Expand()
    {
        IsExpanded = true;
        _ = UpdateDescriptionAsync();
    }

    private async System.Threading.Tasks.Task UpdateDescriptionAsync()
    {
        if (IsLoadingDescription) return;

        bool autoTranslate = false;
        try 
        {
            var configService = CommunityToolkit.Mvvm.DependencyInjection.Ioc.Default.GetService<Services.IConfigService>();
            if (configService != null) autoTranslate = configService.Config.AutoTranslateDescriptions;
        } 
        catch { }

        // 1. 如果尚未获取原版描述，则去获取
        if (string.IsNullOrEmpty(_originalDescription))
        {
            IsLoadingDescription = true;
            Description = "正在加载...";

            string fetchedDesc = "";
            var desc = RemoteInfo?.Description;
            if (!string.IsNullOrWhiteSpace(desc))
            {
                fetchedDesc = desc;
            }
            else if (!string.IsNullOrWhiteSpace(RemoteInfo?.HomePage))
            {
                fetchedDesc = await FetchGitHubDescriptionAsync(RemoteInfo.HomePage);
            }
            else
            {
                fetchedDesc = "暂无信息";
            }
            
            _originalDescription = fetchedDesc;
            IsLoadingDescription = false;
        }

        // 2. 判断是否需要翻译，且不需要对“暂无信息”进行翻译
        if (autoTranslate && _originalDescription != "暂无信息")
        {
            if (string.IsNullOrEmpty(_translatedDescription))
            {
                IsLoadingDescription = true;
                Description = "正在翻译...";
                _translatedDescription = await Helpers.BingTranslateHelper.TranslateToChineseAsync(_originalDescription);
                IsLoadingDescription = false;
            }
            Description = string.IsNullOrEmpty(_translatedDescription) ? _originalDescription : _translatedDescription;
        }
        else
        {
            Description = _originalDescription;
        }
    }

    private async System.Threading.Tasks.Task<string> FetchGitHubDescriptionAsync(string repo)
    {
        string repoPath;
        if (repo.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(repo);
            repoPath = uri.AbsolutePath.Trim('/');
        }
        else
        {
            repoPath = repo.Trim('/');
        }

        try
        {
            using var client = new System.Net.Http.HttpClient();
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MdModManager/1.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

            var apiUrl = $"https://api.github.com/repos/{repoPath}";
            var json = await client.GetStringAsync(apiUrl);

            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var githubDesc = doc.RootElement.TryGetProperty("description", out var prop)
                ? prop.GetString()
                : null;

            return string.IsNullOrWhiteSpace(githubDesc) ? "暂无信息" : githubDesc;
        }
        catch
        {
            return "暂无信息";
        }
    }

    /// <summary>供下载列表"再次下载"按钮文本使用，由 ViewModel 在构建时赋值</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotLocallyInstalled), nameof(ShowNotInstalledBadge),
        nameof(DownloadListHasUpdate), nameof(DownloadListIsUpToDate), nameof(ShowLatest))]
    private bool _isLocallyInstalled;

    /// <summary>下载列表中未安装状态（= !IsLocallyInstalled），用于 XAML 条件显示</summary>
    public bool IsNotLocallyInstalled => !IsLocallyInstalled;

    /// <summary>
    /// 仅在"下载"列表（FilePath 为空）且本地未安装且不兼容时显示"未安装"徽章。
    /// 本地/更新列表的条目 FilePath 非空，不应显示"未安装"文字。
    /// </summary>
    public bool ShowNotInstalledBadge => string.IsNullOrEmpty(FilePath) && !IsLocallyInstalled && !IsIncompatible;
    public bool ShowLatest => DownloadListIsUpToDate && !IsStaged;
    public bool CanViewHistory => string.IsNullOrEmpty(FilePath) && RemoteInfo?.SHA256 is { Length: 64 } hash && hash.All(char.IsAsciiHexDigit);
    public bool HasUploader => !string.IsNullOrWhiteSpace(RemoteInfo?.Uploader);
    public bool CanOpenUploader => HasUploader && RemoteInfo?.UploaderProfile is { Length: 32 or 64 } id && id.All(char.IsAsciiHexDigit);
    public bool HasRepository => Uri.TryCreate(RemoteInfo?.HomePage, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" && string.IsNullOrEmpty(uri.UserInfo);
    public bool IsRequired => string.IsNullOrEmpty(FilePath) && FileName.Equals("BetterMD.dll", StringComparison.OrdinalIgnoreCase);
    public const int PromotionSeconds = 72 * 3600;
    internal long PromotionTime(long now) =>
        string.IsNullOrEmpty(FilePath) && !IsDeprecated && (!IsRequired || RemoteInfo?.LastUpdated != null) &&
        (RemoteInfo?.LastUpdated ?? RemoteInfo?.FirstPublished) is long published &&
        published > 0 && published <= now && now - published < PromotionSeconds
            ? published : 0;
    public bool IsNewUpload => RemoteInfo?.LastUpdated == null && PromotionTime(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) != 0;
    public bool IsRecentlyUpdated => RemoteInfo?.LastUpdated != null && PromotionTime(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) != 0;

    /// <summary>该 mod 与当前游戏版本不兼容（GameVersion 非"*"且不匹配游戏版本），由 ViewModel 赋值</summary>
    [ObservableProperty]
    private bool _isIncompatible;

    /// <summary>使用远端目录的废弃状态，与启动提醒一致。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNewUpload), nameof(IsRecentlyUpdated))]
    private bool _isDeprecated;

    public string? DeprecationReason => IsDeprecated ? RemoteInfo?.DeprecationReason : null;

    /// <summary>下载列表中对应的本地已安装版本（用于版本比较状态显示）</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DownloadListHasUpdate), nameof(DownloadListIsUpToDate), nameof(ShowLatest))]
    private string? _localInstalledVersion;

    /// <summary>对应的 ModLinks 远端信息（null = 本地独有，不在 ModLinks 中）</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRepository), nameof(IsRequired), nameof(IsNewUpload), nameof(IsRecentlyUpdated))]
    private ModInfo? _remoteInfo;
    public string DownloadCountText => RemoteInfo?.DownloadCount?.ToString("N0") ?? "—";

    internal void SetDownloadCount(long count)
    {
        if (RemoteInfo == null || RemoteInfo.DownloadCount >= count) return;
        RemoteInfo.DownloadCount = count;
        OnPropertyChanged(nameof(DownloadCountText));
    }

    internal string? StagedVersion { get; set; }

    // 不把无法比较的版本、构建标记或末尾补零当作更新。
    internal static bool IsNewer(string? remote, string? installed)
    {
        static (System.Version? Number, string? Preview) Parse(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return default;
            var parts = value.Trim().TrimStart('v', 'V').Split('+', 2)[0].Split('-', 2);
            var number = parts[0].Contains('.') ? parts[0] : parts[0] + ".0";
            if (!System.Version.TryParse(number, out var v)) return default;
            return (new System.Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision)),
                parts.Length == 2 ? parts[1] : null);
        }
        var next = Parse(remote);
        var current = Parse(installed);
        if (next.Number == null || current.Number == null) return false;
        if (next.Number != current.Number) return next.Number > current.Number;
        if (current.Preview == null) return false;
        if (next.Preview == null) return true;
        var a = next.Preview.Split('.');
        var b = current.Preview.Split('.');
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            if (a[i] == b[i]) continue;
            var numericA = int.TryParse(a[i], out var x);
            var numericB = int.TryParse(b[i], out var y);
            if (numericA != numericB) return numericB;
            return numericA ? x > y : string.CompareOrdinal(a[i], b[i]) > 0;
        }
        return a.Length > b.Length;
    }

    public bool HasUpdate => IsNewer(RemoteInfo?.Version, Version)
        && (string.IsNullOrEmpty(StagedVersion) || IsNewer(RemoteInfo?.Version, StagedVersion));

    public bool DownloadListHasUpdate => IsLocallyInstalled && IsNewer(RemoteInfo?.Version, LocalInstalledVersion);

    /// <summary>本地已安装且版本相同或更高（用于下载列表显示"最新版本"）</summary>
    public bool DownloadListIsUpToDate => IsLocallyInstalled && !DownloadListHasUpdate;

    public string FileName => !string.IsNullOrEmpty(FilePath)
        ? Path.GetFileName(FilePath)
        : RemoteInfo?.FileName ?? "";

    /// <summary>可以执行更新操作 = 有更新 AND 本地文件存在（排除下载Tab中的远端条目）</summary>
    public bool CanUpdate => !IsPendingDelete && !IsStaged && !string.IsNullOrEmpty(FilePath) && HasUpdate;

    /// <summary>远端版本号文本（用于状态栏显示"有更新可用: x.x.x"）</summary>
    public string RemoteVersionText => RemoteInfo?.Version ?? "";

    /// <summary>本地列表中"有更新可用"的状态显示文本</summary>
    public string UpdateAvailableText => string.Format(MdModManager.Services.I18nService.Instance["Str_392"], RemoteVersionText);

    public string DisplayVersion => string.Format(MdModManager.Services.I18nService.Instance["Str_394"], Version);
    public string DisplayAuthor => string.Format(MdModManager.Services.I18nService.Instance["Str_395"], Author);

    /// <summary>Mod 对应的配置文件路径 (UserData 目录下)</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConfigFile))]
    private string? _configFilePath;

    /// <summary>是否存在配置文件</summary>
    public bool HasConfigFile => !string.IsNullOrEmpty(ConfigFilePath);
}
