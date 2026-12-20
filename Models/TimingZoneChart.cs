using System.Text.Json.Serialization;

namespace MdModManager.Models;

// 使用公共下载队列所需的基础字段，专区信息仅由专区接口提供。
public sealed class TimingZoneChart : MdmcChart
{
    [JsonPropertyName("hasTiming")]
    public bool HasTiming { get; set; }

    [JsonPropertyName("size")]
    public long ZoneSize { get; set; }

    [JsonIgnore]
    public string ZoneSizeText => $"{ZoneSize / 1048576d:0.##} MiB";

    [JsonIgnore]
    public bool IsOwnUpload { get; internal set; }
}
