using MdModManager.Services;
using System.Text.Json.Serialization;

namespace MdModManager.Models;

public sealed record AvatarRef(string ChartId, int Slot, string? Name)
{
    internal LobbyAvatarSource? Lobby { get; init; }
    internal bool LocalOnly { get; init; }
    internal int RankRevision { get; init; }
}

// 使用公共下载队列所需的基础字段，专区信息仅由专区接口提供。
public sealed class TimingZoneChart : MdmcChart
{
    [JsonPropertyName("zoneMatch")] public bool ZoneMatch { get; set; }
    [JsonPropertyName("zoneChartId")] public string? ZoneChartId { get; set; }
    [JsonPropertyName("zoneChartUid")] public long? ZoneChartUid { get; set; }
    // 联机谱包保留自己的下载标识，个人点赞和变更通知使用匹配到的专区谱面。
    [JsonIgnore] internal string? LikeId => !IsLobby ? Id : !ZoneMatch ? null : ZonePublished ? Id : ZoneChartId;
    [JsonIgnore] internal long LikeUid => IsLobby ? ZoneChartUid ?? Uid : Uid;
    [JsonIgnore] public bool IsLobby { get; internal set; }
    [JsonIgnore] public bool ShowZoneStats => !IsLobby || ZoneMatch;
    [JsonIgnore] internal long ShareUid => IsLobby ? (ZonePublished ? ZoneChartUid ?? 0 : 0) : Uid;
    // 单个难度匹配仅用于显示统计。举报和发言需要已上架的同一谱包。
    [JsonPropertyName("zonePublished")] public bool ZonePublished { get; set; }
    [JsonIgnore] public bool CanInteract => !IsLobby || ZonePublished;
    [JsonIgnore] public bool CommunityEnabled { get; internal set; }
    private bool _liked, _liking;
    [JsonIgnore] public bool Liked
    {
        get => _liked;
        internal set
        {
            if (!SetProperty(ref _liked, value) || value || LikedAt == null) return;
            LikedAt = null;
            OnPropertyChanged(nameof(LikeTime));
        }
    }
    [JsonIgnore] public bool Liking { get => _liking; internal set => SetProperty(ref _liking, value); }
    internal int? LikesSession { get; set; }
    internal long LikeRevision { get; set; }
    [JsonPropertyName("likedAt")] public long? LikedAt { get; set; }
    [JsonIgnore] public string? LikeTime => LikedAt is > 0 and <= 253402300799999
        ? string.Format(I18nService.Instance["Favorites_LikedAt"], DateTimeOffset.FromUnixTimeMilliseconds(LikedAt.Value).ToLocalTime())
        : null;
    [JsonIgnore] public bool UseLocalAvatars { get; internal set; }
    [JsonPropertyName("chartUid")] public long Uid { get; set; }
    [JsonPropertyName("description")] public string? Description { get; set; }
    [JsonPropertyName("chartTags")] public Dictionary<int, string[]>? ChartTags { get; set; }
    public Dictionary<int, int[]>? Vectors { get; set; }
    [JsonPropertyName("library")] public int LibraryFlag { get; set; }
    [JsonIgnore] public bool Library => LibraryFlag != 0;
    public double Heat { get; set; }
    public long FirstPublished { get; set; }
    public int WeeklyDownloads { get; set; }
    [JsonPropertyName("revision")] public int Revision { get; set; } = 1;
    [JsonIgnore] public string VersionText => $"v{Revision}  ·  {ZoneSizeText}";
    [JsonIgnore] public bool TransfersEnabled { get; internal set; }

    [JsonPropertyName("hasTiming")]
    public bool HasTiming
    {
        get => Features.HasTiming;
        set => Features = Features.Merge(new(HasTiming: value));
    }

    [JsonPropertyName("downloadCount")]
    public long DownloadCount { get; set; }

    [JsonIgnore]
    public string DownloadCountText => DownloadCount.ToString("N0");

    [JsonPropertyName("uploader")]
    public string Uploader { get; set; } = I18nService.Instance["Common_Unknown"];

    [JsonPropertyName("motionSha")] public string? MotionSha { get; set; }

    [JsonPropertyName("hasPreview")]
    public bool HasPreview { get; set; }

    [JsonIgnore]
    public string UploadedText => UploadedAt?.ToLocalTime().ToString("yyyy-MM-dd  HH:mm") ?? I18nService.Instance["Common_Unknown"];

    [JsonPropertyName("size")]
    public long ZoneSize { get; set; }

    [JsonIgnore]
    public string ZoneSizeText => $"{ZoneSize / 1048576d:0.##} MiB";

}
