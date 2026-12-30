using System.Net;
using System.Net.Http;
using System.IO;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using MdModManager.Models;

namespace MdModManager.Services;

internal sealed class CommunityRateLimitException(string message) : InvalidOperationException(message);

internal static partial class TimingZoneService
{
    private static readonly HttpClient CommunityHttp = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(135), MaxResponseContentBufferSize = 1048576 };
    private static readonly JsonSerializerOptions Payload = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static async Task<JsonElement> CommunityAsync(object data, CancellationToken ct, bool guest = false)
    {
        using var response = await SendCommunityAsync(data, ct, guest);
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    internal static Task<JsonElement> AccountListAsync(ZoneList kind, object payload, string array,
        CancellationToken ct, bool refresh = false)
        => ZoneListCache.ReadAsync(kind,JsonSerializer.Serialize(payload),array,async token =>
        {
            using var response = await SendCommunityAsync(payload,token,list:true);
            return await response.Content.ReadFromJsonAsync<JsonElement>(token);
        },ct,refresh);

    private static async Task<HttpResponseMessage> SendCommunityAsync(object data, CancellationToken ct, bool guest = false,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead, bool list = false, bool modStart = false)
    {
        var grant = TimingUploadPage.DownloadGrant;
        if (!guest && grant.Length == 0) throw new InvalidOperationException(I18nService.Instance["HubX_Login"]);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(data, Payload);
        if (bytes.Length > (modStart ? 8192 : 1024)) throw new InvalidOperationException(I18nService.Instance["HubX_TooLong"]);
        var (token, path) = await AuthenticateAsync(ct);
        const string route = "mail/permissions";
        using var request = new HttpRequestMessage(HttpMethod.Post, Api + route) { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        TimingDevice.Sign(request, route, bytes, grant);
        var response = await (list ? ListHttp : CommunityHttp).SendAsync(request, completion, ct);
        try
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized) File.Delete(path);
            if (grant != TimingUploadPage.DownloadGrant) throw new InvalidOperationException(I18nService.Instance["HubX_Login"]);
            if (response.IsSuccessStatusCode) return response;
            var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            var reason = result.TryGetProperty("error", out var message) ? message.GetString() : null;
            reason ??= I18nService.Instance["HubX_Error"];
            if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new CommunityRateLimitException(reason);
            throw new InvalidOperationException(reason);
        }
        catch { response.Dispose(); throw; }
    }

    internal static async Task<JsonElement> StartModAsync(object payload, CancellationToken ct)
    {
        using var response = await SendCommunityAsync(payload,ct,modStart:true);
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    internal static async Task<ModHistoryPage> ModHistoryAsync(string id, int page, CancellationToken ct)
    {
        if (id.Length != 64 || !id.All(char.IsAsciiHexDigit) || page < 1) throw new InvalidDataException();
        var url = Api + $"charts?mods=1&history={id}&page={page}";
        var data = await PublicListAsync(ZoneList.Mods,url,"items",ct);
        return data.Deserialize<ModHistoryPage>(JsonSerializerOptions.Web) ?? throw new InvalidDataException();
    }

    internal static async Task ReadReviewTrackAsync(string ticket, string id, long size, Stream output,
        Action<int> progress, CancellationToken ct)
    {
        if (size is <= 0 or > 300 * 1048576 || id.Length != 64 || !id.All(char.IsAsciiHexDigit))
            throw new InvalidDataException();
        var grant = TimingUploadPage.DownloadGrant;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var token = timeout.Token;
        using var response = await SendCommunityAsync(new { manage = "packDownload", id = ticket, track = id },
            token, completion: HttpCompletionOption.ResponseHeadersRead);
        if (response.StatusCode != HttpStatusCode.OK) throw new InvalidDataException();
        // Pending uploads are streamed privately. Published tracks use a signed singles URL.
        var content = response.Content;
        var direct = content.Headers.ContentType?.MediaType == "application/json"
            ? await content.ReadFromJsonAsync<DirectDownload>(token) : null;
        if (direct != null && direct.Size != size) throw new InvalidDataException();
        using var file = direct == null ? null : await OpenDirectAsync(direct, id, 0, token, singlesOnly: true);
        if (file == null && (content.Headers.ContentLength != size ||
            content.Headers.ContentType?.MediaType != "application/octet-stream")) throw new InvalidDataException();
        await using var input = await (file?.Content ?? content).ReadAsStreamAsync(token);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long received = 0;
        while (received < size)
        {
            int n = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, size - received)), token);
            if (n == 0) throw new EndOfStreamException();
            if (grant != TimingUploadPage.DownloadGrant) throw new InvalidOperationException(I18nService.Instance["HubX_Login"]);
            hash.AppendData(buffer, 0, n);
            await output.WriteAsync(buffer.AsMemory(0, n), token);
            received += n;
            progress((int)(received * 100 / size));
        }
        if (Convert.ToHexStringLower(hash.GetHashAndReset()) != id) throw new InvalidDataException();
    }

    internal static Task<JsonElement> ModWorksAsync(string? author, CancellationToken ct)
    {
        if (author == null) return AccountListAsync(ZoneList.Mods,new { replay = "mods" },"works",ct);
        var url = Api + "charts?replays=1&works=mods&" + (author.Length == 32 ? "profile=" : "author=");
        return PublicListAsync(ZoneList.Mods,url + Uri.EscapeDataString(author),"works",ct);
    }

    internal static Task<JsonElement> ReplayPageAsync(int page, string q, int sort, ReplayFilter filter, string? author, bool mine, CancellationToken ct)
    {
        var badge = filter.Badge;
        var levels = string.Join(",", filter.Levels);
        if (author == null && (mine || TimingUploadPage.Username != null))
            return AccountListAsync(ZoneList.Replays,new { replay = "list", page, q, sort, badge, levels, mine },"replays",ct);
        var url = Api + $"charts?replays=1&page={page}&sort={sort}&q={Uri.EscapeDataString(q)}";
        if (levels.Length != 0) url += "&levels=" + Uri.EscapeDataString(levels);
        if (badge.Length != 0) url += "&badge=" + Uri.EscapeDataString(badge);
        if (author != null) url += (author.Length == 32 ? "&profile=" : "&author=") + Uri.EscapeDataString(author);
        return PublicListAsync(ZoneList.Replays,url,"replays",ct);
    }
}

internal static class CommunityFiles
{
    private const string ReplayHost = "mdt-replays-1448412421.cos.ap-chengdu.myqcloud.com";
    private const string ModHost = "mdt-mods-1448412421.cos.ap-chengdu.myqcloud.com";
    private static readonly HttpClient Cos = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromMinutes(3), MaxResponseContentBufferSize = 16384 };
    private static Uri Endpoint(JsonElement data, string host, string path)
    {
        if (!Uri.TryCreate(data.GetProperty("url").GetString(), UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" || !uri.IsDefaultPort || uri.Host != host || uri.AbsolutePath != path ||
            uri.Query.Length == 0 || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0)
            throw new InvalidDataException();
        return uri;
    }

    internal static async Task<(bool Created, bool Published)> SubmitAsync(byte[] bytes, string id, CancellationToken ct,
        string? filename = null, string? version = null, string? description = null, string? previous = null,
        string changes = "", string? repository = null)
    {
        var grant = TimingUploadPage.DownloadGrant;
        var md5 = await Task.Run(() => MD5.HashData(bytes), ct);
        var start = new
        {
            replay = "start", kind = filename == null ? "replay" : "mod", size = bytes.Length, id,
            md5 = Convert.ToBase64String(md5), filename, version, description, previous, changes, repository
        };
        var result = filename == null ? await TimingZoneService.CommunityAsync(start, ct)
            : await TimingZoneService.StartModAsync(start, ct);
        if (result.TryGetProperty("duplicate", out var duplicate) && duplicate.GetBoolean()) return (false, false);
        var ticket = result.GetProperty("ticket").GetString();
        if (ticket is not { Length: 32 } || !ticket.All(char.IsAsciiHexDigit)) throw new InvalidDataException();
        var uri = Endpoint(result, ReplayHost, $"/replays/staging/{ticket}.mdrp");
        using var body = new ByteArrayContent(bytes);
        body.Headers.ContentMD5 = md5;
        using var put = await Cos.PutAsync(uri, body, ct);
        if (put.StatusCode != HttpStatusCode.OK) throw new IOException();
        if (grant != TimingUploadPage.DownloadGrant) throw new InvalidOperationException(I18nService.Instance["HubX_Login"]);
        var completed = await TimingZoneService.CommunityAsync(new { replay = "finish", ticket }, ct);
        ZoneListCache.Clear(ZoneList.Mods,ZoneList.Replays);
        return (completed.GetProperty("created").GetBoolean(),
            completed.TryGetProperty("published", out var published) && published.GetBoolean());
    }

    internal static async Task<byte[]> DownloadAsync(string id, bool review, CancellationToken ct, Action<long>? onReplayGrant = null)
    {
        if (id.Length != 64 || !id.All(char.IsAsciiHexDigit)) throw new InvalidDataException();
        var data = review
            ? await TimingZoneService.CommunityAsync(new { manage = "review", id }, ct)
            : await TimingZoneService.CommunityAsync(new { replay = "download", id }, ct, guest: true);
        int size = data.GetProperty("size").GetInt32();
        if (data.GetProperty("id").GetString() != id || size <= 0 || size > (review ? 32 : 50) * 1048576)
            throw new InvalidDataException();
        var uri = review ? Endpoint(data, ModHost, $"/mods/{id}.dll")
                         : Endpoint(data, ReplayHost, $"/replays/files/{id}.mdrp");
        if (!review && data.TryGetProperty("downloadCount", out var total) &&
            total.ValueKind == JsonValueKind.Number && total.TryGetInt64(out var count) && count >= 0)
            onReplayGrant?.Invoke(count);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Range = new RangeHeaderValue(0, size - 1);
        using var response = await Cos.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        var range = response.Content.Headers.ContentRange;
        if (response.StatusCode != HttpStatusCode.PartialContent || range?.From != 0 || range.To != size - 1 ||
            range.Length != size || response.Content.Headers.ContentLength != size) throw new IOException();
        var bytes = new byte[size];
        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
        await input.ReadExactlyAsync(bytes, timeout.Token);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != id) throw new InvalidDataException();
        return bytes;
    }
}
