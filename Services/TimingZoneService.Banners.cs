using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using SkiaSharp;

namespace MdModManager.Services;

public sealed record ProfileBanner(string Profile, string Banner)
{
    [System.Text.Json.Serialization.JsonIgnore] public bool IsOwner { get; init; }
}

internal static partial class TimingZoneService
{
    private static readonly SemaphoreSlim BannerLane = new(1, 1);
    private static DateTimeOffset _bannerBackoff;
    private static (int Session, long Until) _nextBannerChange;
    private static string BannerText(string key) => I18nService.Instance["Assets_Banner" + key];

    private static async Task<string> BannerFailureAsync(HttpResponseMessage response, bool saving, CancellationToken ct)
    {
        string? reason = null;
        try
        {
            var data = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.String) reason = error.GetString();
        }
        catch (JsonException) { }

        return response.StatusCode switch
        {
            HttpStatusCode.Forbidden when !saving && reason?.Contains("仅限中国大陆") == true => BannerText("Region"),
            HttpStatusCode.Forbidden when saving => I18nService.Instance["Social_Login"],
            HttpStatusCode.Unauthorized => I18nService.Instance["Social_Login"],
            HttpStatusCode.Conflict when saving => I18nService.Instance["Social_Login"],
            HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge when saving => BannerText("Invalid"),
            HttpStatusCode.TooManyRequests when reason?.Contains("额度不足") == true => BannerText("Quota"),
            HttpStatusCode.TooManyRequests when saving && reason?.Contains("横幅") != true => BannerText("Busy"),
            HttpStatusCode.TooManyRequests => BannerText("Traffic"),
            HttpStatusCode.ServiceUnavailable => BannerText("Unavailable"),
            HttpStatusCode.NotFound or HttpStatusCode.Conflict when !saving => BannerText("Changed"),
            _ => BannerText(saving ? "Failed" : "ReadFailed")
        };
    }

    // The server re-encodes the JPEG. Keep the uploader's preview separate from verified COS bytes.
    private static string OwnerPreviewPath(string profile) => Path.Combine(CacheDir, $"owner-banner-{profile}.preview");

    private static void RememberBanner(ProfileBanner item, byte[]? image)
    {
        var path = OwnerPreviewPath(item.Profile);
        if (image == null)
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return;
        }
        CacheWrite(path, [.. Convert.FromHexString(item.Banner), .. SHA256.HashData(image), .. image]);
    }

    internal static byte[]? OwnerPreview(ProfileBanner item)
    {
        if (!item.IsOwner || item.Profile.Length != 32 || !item.Profile.All(char.IsAsciiHexDigit)
            || item.Banner.Length != 64 || !item.Banner.All(char.IsAsciiHexDigit)) return null;
        try
        {
            var file = new FileInfo(OwnerPreviewPath(item.Profile));
            if (!file.Exists || file.Length is <= 64 or > 65600) return null;
            var data = File.ReadAllBytes(file.FullName);
            if (data.Length > 64 && data.AsSpan(0, 32).SequenceEqual(Convert.FromHexString(item.Banner))
                && data.AsSpan(32, 32).SequenceEqual(SHA256.HashData(data.AsSpan(64)))) return data[64..];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static string BannerHash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    internal static byte[] PrepareBanner(Stream stream)
    {
        if (stream.Length is <= 0 or > 12 * 1024 * 1024) throw new InvalidDataException();
        using var codec = SKCodec.Create(stream);
        if (codec == null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg)
            || codec.Info.Width is < 1 or > 8192 || codec.Info.Height is < 1 or > 8192
            || (long)codec.Info.Width * codec.Info.Height > 24000000) throw new InvalidDataException();
        var origin = (int)codec.EncodedOrigin;
        using var source = SKBitmap.Decode(codec) ?? throw new InvalidDataException();
        using var target = new SKBitmap(1014, 334);
        using var canvas = new SKCanvas(target);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
        canvas.Clear(SKColors.Black);
        canvas.Translate(507, 167);
        bool swap = origin >= 5;
        float scale = Math.Max(1014f / (swap ? source.Height : source.Width), 334f / (swap ? source.Width : source.Height));
        canvas.Scale(scale);
        // EXIF orientations 5–8 swap the axes before the centre crop.
        canvas.RotateDegrees(origin switch { 3 or 4 => 180, 5 or 8 => -90, 6 or 7 => 90, _ => 0 });
        if (origin is 2 or 4 or 5 or 7) canvas.Scale(-1, 1);
        canvas.DrawBitmap(source, -source.Width / 2f, -source.Height / 2f, paint);
        foreach (var quality in new[] { 90, 86, 80, 74, 66, 58, 48, 38, 28, 18, 10 })
        {
            using var jpg = target.Encode(SKEncodedImageFormat.Jpeg, quality);
            if (jpg.Size <= (quality == 10 ? 65536 : 57344)) return jpg.ToArray();
        }
        throw new InvalidDataException();
    }

    internal static async Task<ProfileBanner> SaveBannerAsync(byte[]? image, int session, CancellationToken ct)
    {
        var grant = TimingUploadPage.DownloadGrant;
        if (grant.Length != 43 || session != TimingUploadPage.SessionVersion)
            throw new InvalidOperationException(I18nService.Instance["Social_Login"]);
        var remaining = _nextBannerChange.Until - Environment.TickCount64;
        if (_nextBannerChange.Session == session && remaining > 0)
            throw new InvalidOperationException(string.Format(BannerText("Wait"), (remaining + 999) / 1000));
        var data = image ?? "-"u8.ToArray();
        using var content = new ByteArrayContent(data);
        using var response = await UploadAsync(Http, content, grant + ":banner:" + BannerHash(data), ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(await BannerFailureAsync(response, true, ct));
        var result = await response.Content.ReadFromJsonAsync<ProfileBanner>(cancellationToken: ct);
        if (result is not { Profile.Length: 32 } || result.Banner?.Length != (image == null ? 0 : 64)
            || !result.Profile.All(char.IsAsciiHexDigit) || !result.Banner.All(char.IsAsciiHexDigit))
            throw new InvalidDataException(BannerText("Failed"));
        _nextBannerChange = (session, Environment.TickCount64 + 10000);
        await Task.Run(() => RememberBanner(result, image));
        return result;
    }

    internal static async Task<byte[]?> FetchBannerAsync(ProfileBanner item, CancellationToken ct)
    {
        var (profile, banner) = item;
        if (profile.Length != 32 || banner.Length != 64 || !profile.All(char.IsAsciiHexDigit) ||
            !banner.All(char.IsAsciiHexDigit)) return null;
        await BannerLane.WaitAsync(ct);
        try
        {
            string path = Path.Combine(CacheDir, $"banner-{profile}.jpg");
            try
            {
                if (new FileInfo(path) is { Exists: true, Length: > 0 and <= 65536 })
                {
                    var cached = await File.ReadAllBytesAsync(path, ct);
                    if (BannerHash(cached) == banner) return cached;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            if (_bannerBackoff > DateTimeOffset.UtcNow) throw new InvalidOperationException(BannerText("Traffic"));
            using var response = await MailAsync("mail/permissions", JsonSerializer.SerializeToUtf8Bytes(new { profile, banner }), "", ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                _bannerBackoff = DateTimeOffset.UtcNow + (response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1));
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(await BannerFailureAsync(response, false, ct));
            var grant = await response.Content.ReadFromJsonAsync<DirectDownload>(cancellationToken: ct);
            if (grant is not { Size: > 0 and <= 65536 } || !Uri.TryCreate(grant.Url, UriKind.Absolute, out var url)
                || url.Scheme != "https" || !url.IsDefaultPort || url.UserInfo != "" || url.Fragment != "" ||
                url.Host != "musetool-timing-1448412421.cos.ap-chengdu.myqcloud.com" ||
                (url.AbsolutePath != $"/charts/banners/{profile}/0.jpg" && url.AbsolutePath != $"/charts/banners/{profile}/1.jpg"))
                return null;
            using var get = new HttpRequestMessage(HttpMethod.Get, url);
            get.Headers.Range = new RangeHeaderValue(0, grant.Size - 1);
            get.Headers.Add("x-cos-traffic-limit", "1000000");
            using var file = await Http.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, ct);
            var range = file.Content.Headers.ContentRange;
            if (file.StatusCode != HttpStatusCode.PartialContent || range?.From != 0 || range.To != grant.Size - 1 ||
                range.Length != grant.Size || file.Content.Headers.ContentLength != grant.Size) return null;
            var bytes = await file.Content.ReadAsByteArrayAsync(ct);
            if (BannerHash(bytes) != banner) return null;
            CacheWrite(path, bytes);
            try
            {
                foreach (var old in new DirectoryInfo(CacheDir).EnumerateFiles("banner-*.jpg")
                    .OrderByDescending(f => f.LastWriteTimeUtc).Skip(128)) old.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return bytes;
        }
        finally { BannerLane.Release(); }
    }
}
