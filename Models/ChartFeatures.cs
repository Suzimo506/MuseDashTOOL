using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MdModManager.Models;

public readonly record struct ChartFeatures(bool HasTiming = false, bool HasVideo = false, bool HasTalk = false)
{
    public ChartFeatures Merge(ChartFeatures other) => new(
        HasTiming || other.HasTiming, HasVideo || other.HasVideo, HasTalk || other.HasTalk);

    // 旧仓库把 VIDEO 等能力写入难度数组。不要用子串匹配误删自定义难度。
    public static ChartFeatures Marker(string? label) => label?.Trim().Trim('[', ']', '【', '】').ToUpperInvariant() switch
    {
        "TIMING" => new(HasTiming: true),
        "VIDEO" or "MV" or "视频" => new(HasVideo: true),
        "TALK" or "对话" or "字幕" => new(HasTalk: true),
        _ => default
    };

    internal static ChartFeatures ParseFields(Dictionary<string, JsonElement>? data)
    {
        ChartFeatures features = default;
        if (data == null) return features;
        foreach (var (key, value) in data)
        {
            var field = key.Replace("_", "").ToLowerInvariant();
            if (field is "tags" or "features" or "difficulties" && value.ValueKind == JsonValueKind.Array)
            {
                foreach (var tag in value.EnumerateArray())
                    if (tag.ValueKind == JsonValueKind.String) features = features.Merge(Marker(tag.GetString()));
                continue;
            }
            if (value.ValueKind != JsonValueKind.True &&
                !(value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n) && n == 1) &&
                !(value.ValueKind == JsonValueKind.String && (value.GetString() == "1" ||
                    string.Equals(value.GetString(), "true", StringComparison.OrdinalIgnoreCase)))) continue;
            features = features.Merge(field switch
            {
                "timing" or "hastiming" => new(HasTiming: true),
                "video" or "hasvideo" or "mv" or "hasmv" => new(HasVideo: true),
                "talk" or "hastalk" or "subtitles" or "hassubtitles" => new(HasTalk: true),
                _ => default
            });
        }
        return features;
    }
}

// 兼容各谱面源返回的 camelCase / snake_case 字段，不保留无关的扩展数据。
public abstract class ChartFeatureSource : ObservableObject, IJsonOnDeserialized
{
    [JsonPropertyName("chartFeatures")]
    public ChartFeatures Features { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    void IJsonOnDeserialized.OnDeserialized()
    {
        Features = Features.Merge(ChartFeatures.ParseFields(ExtensionData));
        ExtensionData = null;
    }
}
