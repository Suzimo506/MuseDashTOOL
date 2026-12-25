using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using MdModManager.Models;

namespace MdModManager.Services;

internal static partial class TimingZoneService
{
    // Editing must use a fresh revision from the server, never the bundled fallback.
    internal static async Task<NewsInfo> FetchNewsAsync(CancellationToken ct)
    {
        var data = JsonSerializer.Deserialize(await HomeFeedReader.FetchAsync("news&all=1", ct), AppJsonContext.Default.NewsInfo);
        return data is { Revision: >= 0, Items: not null } ? data : throw new InvalidDataException();
    }

    internal static async Task<int> PublishNewsAsync(NewsInfo story, byte[]? image, bool remove, CancellationToken ct)
    {
        var grant = TimingUploadPage.DownloadGrant;
        if (grant.Length != 43) throw new InvalidOperationException(I18nService.Instance["Social_Login"]);
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            mode = story.Id.Length == 0 ? "create" : "edit", id = story.Id,
            revision = story.Revision, title = story.Title, content = story.Content,
            title_en = story.TitleEn, content_en = story.ContentEn,
            carousel = story.Carousel, notice = story.Notice,
            art = image != null ? "replace" : remove ? "remove" : "keep", image
        });
        grant += ":news:" + Convert.ToHexStringLower(SHA256.HashData(body));
        using var response = await UploadAsync(Http, new ByteArrayContent(body), grant, ct);
        var data = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        if (!response.IsSuccessStatusCode || !data.TryGetProperty("saved", out var ok) || ok.ValueKind != JsonValueKind.True)
            throw new InvalidOperationException(data.TryGetProperty("error", out var error)
                ? error.GetString() : I18nService.Instance["Manage_failed"]);
        return data.GetProperty("revision").GetInt32();
    }
}
