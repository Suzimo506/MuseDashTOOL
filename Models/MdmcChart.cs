using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using AsyncImageLoader;
using CommunityToolkit.Mvvm.DependencyInjection;

namespace MdModManager.Models;

public class MdmcSheet : ChartFeatureSource
{
    public string? ChartHash { get; set; }
    public int Slot { get; set; }
    [JsonPropertyName("scene")]
    public string? Scene { get; set; }

    [JsonPropertyName("difficulty")]
    public string Difficulty { get; set; } = string.Empty;

    [JsonIgnore]
    public bool HasDifficulty => !string.IsNullOrWhiteSpace(Difficulty) && Difficulty.Trim() != "0";

    [JsonPropertyName("rankedDifficulty")]
    public int RankedDifficulty { get; set; }

    [JsonPropertyName("charter")]
    public string Charter { get; set; } = string.Empty;
}

public partial class MdmcChart : ChartFeatureSource
{
    private ChartDownloadFeedback? _downloadFeedback;
    [JsonIgnore] public ChartDownloadFeedback DownloadFeedback => _downloadFeedback ??= ChartDownloadFeedback.For(Id);

    [JsonIgnore] public ChartFeatures DisplayFeatures =>
        this is TimingZoneChart { ShowZoneStats: false } ? default : Features;

    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("titleRomanized")]
    public string? TitleRomanized { get; set; }

    [JsonPropertyName("artist")]
    public string Artist { get; set; } = string.Empty;

    [JsonPropertyName("charter")]
    public string Charter { get; set; } = string.Empty;

    [JsonPropertyName("bpm")]
    public string Bpm { get; set; } = string.Empty;

    /// <summary>封面图，延迟加载</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private Avalonia.Media.Imaging.Bitmap? _coverImage;

    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isPlaying;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShouldShowAnimatedCover))]
    [NotifyPropertyChangedFor(nameof(ShouldShowStaticCover))]
    [property: JsonIgnore]
    private bool _isAnimatedCoverPlaybackEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayCoverSource))]
    [NotifyPropertyChangedFor(nameof(HasDisplayCoverSource))]
    [NotifyPropertyChangedFor(nameof(HasAnimatedDisplayCoverSource))]
    [NotifyPropertyChangedFor(nameof(HasStaticDisplayCoverSource))]
    [NotifyPropertyChangedFor(nameof(AnimatedDisplayCoverSource))]
    [NotifyPropertyChangedFor(nameof(StaticDisplayCoverSource))]
    [NotifyPropertyChangedFor(nameof(ShouldShowAnimatedCover))]
    [NotifyPropertyChangedFor(nameof(ShouldShowStaticCover))]
    [property: JsonIgnore]
    private string? _resolvedCoverSource;

    /// <summary>搜索关键词，用于高亮显示</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private string _searchText = string.Empty;

    [JsonPropertyName("ranked")]
    public bool Ranked { get; set; }

    private List<MdmcSheet> _sheets = [];

    [JsonPropertyName("sheets")]
    public List<MdmcSheet> Sheets
    {
        get => _sheets;
        set
        {
            _sheets = value ?? [];
            foreach (var sheet in _sheets)
                Features = Features.Merge(sheet.Features).Merge(ChartFeatures.Marker(sheet.Difficulty));
        }
    }

    [JsonPropertyName("likesCount")]
    public int LikesCount { get => _likesCount; set => SetProperty(ref _likesCount, value); }
    private int _likesCount;

    [JsonPropertyName("uploadedAt")]
    public DateTime? UploadedAt { get; set; }

    // 整合包自定义 URL 支持
    [property: JsonIgnore]
    public string? CustomCoverUrl { get; set; }
    
    [property: JsonIgnore]
    public string? CustomDemoUrl { get; set; }
    
    [property: JsonIgnore]
    public string? CustomDemoMp3Url { get; set; }
    
    [property: JsonIgnore]
    public string? CustomDownloadUrl { get; set; }

    [property: JsonIgnore]
    public string? SourceCategoryName { get; set; }

    [property: JsonIgnore]
    public bool IsCommunitySource { get; set; }

    // 派生 URL
    [JsonIgnore]
    public IAsyncImageLoader? CoverLoader => this is TimingZoneChart ? Services.ZoneImageLoader.Instance : Helpers.OptimizedImageLoader.ChartCoverLoader;

    [JsonIgnore]
    public string? DisplayCoverSource => !string.IsNullOrWhiteSpace(ResolvedCoverSource)
        ? ResolvedCoverSource
        : (!string.IsNullOrWhiteSpace(CustomCoverUrl) ? CustomCoverUrl : null);

    [JsonIgnore]
    public bool HasDisplayCoverSource => !string.IsNullOrWhiteSpace(DisplayCoverSource);

    [JsonIgnore]
    public bool HasAnimatedDisplayCoverSource => HasGifLikeSource(DisplayCoverSource);

    [JsonIgnore]
    public bool HasStaticDisplayCoverSource => HasDisplayCoverSource && !HasAnimatedDisplayCoverSource;

    [JsonIgnore]
    public string? AnimatedDisplayCoverSource
    {
        get
        {
            if (!HasAnimatedDisplayCoverSource) return null;
            var source = DisplayCoverSource;
            if (string.IsNullOrWhiteSpace(source)) return null;
            // 只返回本地文件路径，防止 AnimatedImage 库在 UI 线程同步下载远程 GIF
            if (Uri.TryCreate(source, UriKind.Absolute, out var uri))
                return uri.IsFile ? source : null;
            return source;
        }
    }

    [JsonIgnore]
    public string? StaticDisplayCoverSource => HasStaticDisplayCoverSource ? DisplayCoverSource : null;

    [JsonIgnore]
    public bool ShouldShowAnimatedCover => HasAnimatedDisplayCoverSource && IsAnimatedCoverPlaybackEnabled;

    [JsonIgnore]
    public bool ShouldShowStaticCover => HasStaticDisplayCoverSource || (HasAnimatedDisplayCoverSource && !IsAnimatedCoverPlaybackEnabled);

    public string CoverUrl => !string.IsNullOrWhiteSpace(CustomCoverUrl) ? CustomCoverUrl :
        this is TimingZoneChart ? "" : $"https://cdn.mdmc.moe/charts/{Id}/cover.png";
    public string DemoUrl  => !string.IsNullOrWhiteSpace(CustomDemoUrl) ? CustomDemoUrl : $"https://cdn.mdmc.moe/charts/{Id}/demo.ogg";
    public string DemoMp3Url => !string.IsNullOrWhiteSpace(CustomDemoMp3Url) ? CustomDemoMp3Url : $"https://cdn.mdmc.moe/charts/{Id}/demo.mp3";
    public string DownloadUrl => !string.IsNullOrWhiteSpace(CustomDownloadUrl) ? CustomDownloadUrl : $"https://api.mdmc.moe/v3/charts/{Id}/download";

    // 衍生曲师文本
    [JsonIgnore]
    public string DisplayArtist
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Artist)) return string.Empty;
            var idx = Artist.IndexOf('\n');
            var firstLine = idx >= 0 ? Artist.Substring(0, idx) : Artist;
            var clean = firstLine.Trim();
            bool isEn = MdModManager.Services.I18nService.Instance.CurrentLanguage == "en-US";
            return string.IsNullOrEmpty(clean) ? string.Empty : (isEn ? $"Author: {clean}" : $"曲：{clean}");
        }
    }

    // 衍生谱师文本
    [JsonIgnore]
    public string DisplayCharter
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Charter)) return string.Empty;
            var idx = Charter.IndexOf('\n');
            var firstLine = idx >= 0 ? Charter.Substring(0, idx) : Charter;
            var clean = firstLine.Trim();
            bool isEn = MdModManager.Services.I18nService.Instance.CurrentLanguage == "en-US";
            return string.IsNullOrEmpty(clean) ? string.Empty : (isEn ? $"Charter: {clean}" : $"谱：{clean}");
        }
    }

    /// <summary>副标题：曲 + 谱 (同向排列)</summary>
    public string SubInfo
    {
        get
        {
            var parts = new List<string>();
            bool isEn = MdModManager.Services.I18nService.Instance.CurrentLanguage == "en-US";
            if (!string.IsNullOrEmpty(Artist))  parts.Add(isEn ? $"Author: {Artist}" : $"曲：{Artist}");
            if (!string.IsNullOrEmpty(Charter)) parts.Add(isEn ? $"Charter: {Charter}" : $"谱：{Charter}");
            return string.Join(" | ", parts);
        }
    }

    /// <summary>难度标签列表</summary>
    public List<string> DifficultyLabels
    {
        get
        {
            var labels = new List<string>();
            foreach (var s in Sheets)
                if (this is TimingZoneChart && s.Slot is >= 1 and <= 5
                    ? s.HasDifficulty
                    : !string.IsNullOrEmpty(s.Difficulty) && ChartFeatures.Marker(s.Difficulty) == default)
                    labels.Add(s.Difficulty);
            return labels;
        }
    }

    public void ReleaseResources()
    {
        // 如果谱面正在下载列表中，不要释放其资源
        var downloadService = Ioc.Default.GetService<Services.IDownloadManagerService>();
        if (downloadService?.Tasks.Any(t => t.Chart.Id == Id) == true)
            return;

        CoverImage?.Dispose();
        CoverImage = null;
        ResolvedCoverSource = null;
        IsAnimatedCoverPlaybackEnabled = false;
    }

    private static bool HasGifLikeSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return false;

        if (Uri.TryCreate(source, UriKind.Absolute, out var uri))
        {
            var path = uri.IsFile ? uri.LocalPath : uri.AbsolutePath;
            return string.Equals(Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(Path.GetExtension(source), ".gif", StringComparison.OrdinalIgnoreCase);
    }
}

public class MdmcChartListResponse
{
    [JsonPropertyName("charts")]
    public List<MdmcChart> Charts { get; set; } = new();

    [JsonPropertyName("total")]
    public int Total { get; set; }

    [JsonPropertyName("totalPages")]
    public int TotalPages { get; set; }
}
