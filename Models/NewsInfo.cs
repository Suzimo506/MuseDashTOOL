using System.Text.Json.Serialization;

namespace MdModManager.Models;

// 欢迎页新闻数据
public class NewsInfo
{
    [JsonPropertyName("items")]
    public NewsInfo[]? Items { get; set; }

    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("carousel")]
    public bool Carousel { get; set; } = true;

    [JsonIgnore]
    public string Placement => MdModManager.Services.I18nService.Instance[
        !Carousel ? "Manage_newsPopup" : Notice ? "Manage_newsNotice" : "Manage_newsCarousel"];

    [JsonPropertyName("notice")]
    public bool Notice { get; set; }

    [JsonPropertyName("created")]
    public double? Created { get; set; }

    [JsonIgnore]
    public string PublishedAt => Created is double time
        ? DateTimeOffset.FromUnixTimeSeconds((long)time).ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "";

    [JsonPropertyName("revision")]
    public int Revision { get; set; } = -1;

    [JsonPropertyName("image_sha")]
    public string? ImageSha { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("title_en")]
    public string TitleEn { get; set; } = "";

    [JsonPropertyName("content")]
    public string Content { get; set; } = "";

    [JsonPropertyName("content_en")]
    public string ContentEn { get; set; } = "";

    [JsonPropertyName("url")]
    public string Url { get; set; } = "";

    [JsonPropertyName("image_url")]
    public string? ImageUrl { get; set; }

    [JsonIgnore]
    public string DisplayTitle => MdModManager.Services.I18nService.Instance.CurrentLanguage == "en-US" && !string.IsNullOrEmpty(TitleEn) ? TitleEn : Title;

    [JsonIgnore]
    public string DisplayContent => MdModManager.Services.I18nService.Instance.CurrentLanguage == "en-US" && !string.IsNullOrEmpty(ContentEn) ? ContentEn : Content;
}
