using MdModManager.Services;
using System.Text.Json.Serialization;

namespace MdModManager.Models;

// 使用公共下载队列所需的基础字段，专区信息仅由专区接口提供。
public sealed class TimingZoneChart : MdmcChart
{
    [JsonPropertyName("hasTiming")]
    public bool HasTiming { get; set; }

    [JsonPropertyName("downloadCount")]
    public long DownloadCount { get; set; }

    [JsonIgnore]
    public string DownloadCountText => DownloadCount.ToString("N0");

    [JsonPropertyName("uploader")]
    public string Uploader { get; set; } = I18nService.Instance["Common_Unknown"];

    [JsonPropertyName("hasPreview")]
    public bool HasPreview { get; set; }

    [JsonIgnore]
    public string UploadedText => UploadedAt?.ToLocalTime().ToString("yyyy-MM-dd  HH:mm") ?? I18nService.Instance["Common_Unknown"];

    [JsonPropertyName("size")]
    public long ZoneSize { get; set; }

    [JsonIgnore]
    public string ZoneSizeText => $"{ZoneSize / 1048576d:0.##} MiB";

    [JsonIgnore]
    public bool IsOwnUpload { get; internal set; }
}
