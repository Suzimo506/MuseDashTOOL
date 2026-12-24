using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;

namespace MdModManager.Services;

internal static partial class TimingZoneService
{
    internal sealed record MediaGrant(string Url, string Sha256, int Size);

    internal static async Task<byte[]> FetchCoverAsync(Uri uri)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Add("X-Zone-Media", "cdn-v1");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        var body = response.Content;
        if (body.Headers.ContentType?.MediaType == "application/json")
            return await FetchCdnMediaAsync(body, false, timeout.Token);
        // The local development server can return a thumbnail directly.
        if (body.Headers.ContentType?.MediaType != "image/jpeg") throw new InvalidDataException();
        await body.LoadIntoBufferAsync(1048576, timeout.Token);
        return await body.ReadAsByteArrayAsync(timeout.Token);
    }

    internal static Uri MediaUri(MediaGrant grant, bool audio, bool motion = false)
    {
        var hash = grant.Sha256;
        var folder = audio ? "previews" : motion ? "covers/animated" : "covers";
        var suffix = audio ? "mp3" : motion ? "gif" : "jpg";
        if (hash is not { Length: 64 } || !hash.All(char.IsAsciiHexDigit) ||
            grant.Size < (audio ? 256 : 1) || grant.Size > (audio ? 256000 : 1048576) ||
            !Uri.TryCreate(grant.Url, UriKind.Absolute, out var uri) ||
            uri.GetLeftPart(UriPartial.Path) != $"https://charts.jiazuidi.com/charts/{folder}/{hash}.{suffix}" ||
            uri.UserInfo != "" || uri.Fragment != "" || !uri.Query.StartsWith("?sign=", StringComparison.Ordinal))
            throw new InvalidDataException(I18nService.Instance["Zone_CosUrl"]);
        return uri;
    }

    private static async Task<byte[]> FetchCdnMediaAsync(HttpContent payload, bool audio, CancellationToken ct, string? motionSha = null)
    {
        await payload.LoadIntoBufferAsync(4096, ct);
        var grant = await payload.ReadFromJsonAsync<MediaGrant>(cancellationToken: ct) ?? throw new InvalidDataException();
        if (motionSha != null && grant.Sha256 != motionSha) throw new InvalidDataException();
        // Use a fresh request. Device signatures and account credentials stay on the API host.
        using var request = new HttpRequestMessage(HttpMethod.Get, MediaUri(grant, audio, motionSha != null));
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var body = response.Content;
        if (response.StatusCode != HttpStatusCode.OK ||
            body.Headers.ContentType?.MediaType != (audio ? "audio/mpeg" : motionSha != null ? "image/gif" : "image/jpeg") ||
            (body.Headers.ContentLength is long size && size != grant.Size))
            throw new InvalidDataException(I18nService.Instance["Zone_CosAuth"]);
        await body.LoadIntoBufferAsync(grant.Size, ct);
        var bytes = await body.ReadAsByteArrayAsync(ct);
        if (bytes.Length != grant.Size || Convert.ToHexStringLower(SHA256.HashData(bytes)) != grant.Sha256)
            throw new InvalidDataException(I18nService.Instance["Zone_BadData"]);
        return bytes;
    }
}
