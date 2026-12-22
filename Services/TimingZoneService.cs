using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MdModManager.Models;

namespace MdModManager.Services;

internal static class TimingZoneService
{
    private static readonly string Root = ResolveRoot();
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(25) };
    private static readonly SemaphoreSlim LoginLock = new(1);
    private record ChartPage(List<TimingZoneChart> Charts, int TotalPages, bool TransfersEnabled, bool UploadEnabled, bool WithdrawEnabled);
    private record Session(string Token, long Expires, string Ticket, string Code);

    private static string ResolveRoot()
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("MDT_TIMING_LOCAL") == "1")
            return "http://127.0.0.1:18770/";
#endif
        var endpoint = typeof(TimingZoneService).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "TimingZoneUrl")?.Value;
        if (endpoint == "http://127.0.0.1:18770/") return endpoint;
        return Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
            ? uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/" : "";
    }

    public static string Website => Root.Length > 0 ? Root : throw new InvalidOperationException(I18nService.Instance["Zone_Closed"]);
    private static string Api => Website + "api/";

    public static async Task<(IList<TimingZoneChart> charts, int totalPages, bool transfersEnabled, bool uploadEnabled)> FetchAsync(int page, string query, CancellationToken ct)
    {
        var result = await Http.GetFromJsonAsync<ChartPage>(
            $"{Api}charts?page={page}&q={Uri.EscapeDataString(query)}", ct)
            ?? throw new InvalidDataException(I18nService.Instance["Zone_BadData"]);
        foreach (var chart in result.Charts)
        {
            if (chart.Id.Length != 64 || !chart.Id.All(char.IsAsciiHexDigit))
                throw new InvalidDataException(I18nService.Instance["Zone_BadId"]);
            chart.CustomCoverUrl = Api + "cover/" + chart.Id + "?v=2";
            chart.CustomDownloadUrl = Api + "download/" + chart.Id;
            chart.IsOwnUpload = result.WithdrawEnabled && File.Exists(SessionPath("owner:" + chart.Id));
            chart.SearchText = query;
        }
        return (result.Charts, result.TotalPages, result.TransfersEnabled, result.UploadEnabled);
    }

    public static byte[] SaveReceipt(byte[] data)
    {
        using var doc = JsonDocument.Parse(data);
        var chart = doc.RootElement;
        var id = chart.GetProperty("id").GetString();
        var receipt = chart.GetProperty("receipt").GetString();
        if (id is not { Length: 64 } || !id.All(char.IsAsciiHexDigit) || receipt is not { Length: 43 })
            throw new InvalidDataException(I18nService.Instance["Zone_BadReceipt"]);
        var path = SessionPath("owner:" + id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, ProtectedData.Protect(Encoding.UTF8.GetBytes(receipt), null, DataProtectionScope.CurrentUser));
        return JsonSerializer.SerializeToUtf8Bytes(new { id, title = chart.GetProperty("title").GetString() });
    }

    public static async Task WithdrawAsync(TimingZoneChart chart)
    {
        if (!chart.IsOwnUpload || chart.Id.Length != 64 || !chart.Id.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException(I18nService.Instance["Zone_NoProof"]);
        var path = SessionPath("owner:" + chart.Id);
        var token = ProtectedData.Unprotect(await File.ReadAllBytesAsync(path), null, DataProtectionScope.CurrentUser);
        using var request = new HttpRequestMessage(HttpMethod.Delete, Api + "charts/" + chart.Id);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Encoding.UTF8.GetString(token));
        using var response = await Http.SendAsync(request);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(response.StatusCode == HttpStatusCode.Forbidden
                ? I18nService.Instance["Zone_BadProof"] : I18nService.Instance["Zone_FailedWithdraw"]);
    }

    private static string SessionPath(string uid)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Website + uid)));
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MuseDashTOOL", "Timing", id + ".bin");
    }

    internal static string? MailSessionPath()
    {
        var uid = MuseDashAccountService.ReadRegistryAccountInfo()?.Uid?.ToLowerInvariant();
        return Root.Length > 0 && uid is { Length: 32 } && uid.All(char.IsAsciiHexDigit)
            ? SessionPath("mail-v1:" + uid) : null;
    }

    private static Session? Read(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<Session>(ProtectedData.Unprotect(
                File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is CryptographicException or JsonException or IOException) { return null; }
    }

    private static void Save(string path, Session session)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(session),
            null, DataProtectionScope.CurrentUser));
    }

    private static async Task<(string Token, string Path)> AuthenticateAsync(CancellationToken ct)
    {
        await LoginLock.WaitAsync(ct);
        try
        {
            var uid = MuseDashAccountService.ReadRegistryAccountInfo()?.Uid?.ToLowerInvariant();
            if (uid is not { Length: 32 } || !uid.All(char.IsAsciiHexDigit))
                throw new InvalidOperationException(I18nService.Instance["Zone_NeedLogin"]);
            var path = SessionPath("signed-v1:" + uid);
            var session = Read(path);
            if (session is { Token.Length: > 0 } && session.Expires > DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30)
                return (session.Token, path);

            using var body = JsonContent.Create(new { uid, ticket = session?.Ticket ?? "" });
            await body.LoadIntoBufferAsync();
            using var request = new HttpRequestMessage(HttpMethod.Post, Api + "login") { Content = body };
            TimingDevice.Sign(request, "login", await body.ReadAsByteArrayAsync(ct));
            using var response = await Http.SendAsync(request, ct);
            var data = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            if (response.StatusCode == HttpStatusCode.Gone) File.Delete(path);
            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                var code = data.GetProperty("code").GetString()!;
                Save(path, new("", 0, data.GetProperty("ticket").GetString()!, code));
                throw new InvalidOperationException(string.Format(I18nService.Instance["Zone_Challenge"], code));
            }
            if (!response.IsSuccessStatusCode)
            {
                var hint = session is { Code.Length: > 0 } && response.StatusCode == HttpStatusCode.Forbidden
                    ? string.Format(I18nService.Instance["Zone_Code"], session.Code) : "";
                throw new InvalidOperationException(data.GetProperty("error").GetString() + hint);
            }
            var token = data.GetProperty("token").GetString()!;
            Save(path, new(token, data.GetProperty("expires").GetInt64(), "", ""));
            return (token, path);
        }
        finally { LoginLock.Release(); }
    }

    internal sealed record ObserverTicket(long TimestampUnixMs, string Nonce, string Signature);

    public static async Task<ObserverTicket> GetObserverTicketAsync(string uid, CancellationToken ct)
    {
        if (uid.Length != 32 || !uid.All(char.IsAsciiHexDigit) ||
            !string.Equals(uid, MuseDashAccountService.ReadRegistryAccountInfo()?.Uid, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(I18nService.Instance["Lobby_SignIn"]);
        var body = JsonSerializer.SerializeToUtf8Bytes(new { uid });
        var (token, path) = await AuthenticateAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, Api + "observer") { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        TimingDevice.Sign(request, "observer", body);
        using var response = await Http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized) File.Delete(path);
            if (response.Content.Headers.ContentType?.MediaType == "application/json")
            {
                var error = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
                if (error.TryGetProperty("error", out var message))
                    throw new InvalidOperationException(message.GetString());
            }
            throw new InvalidOperationException(I18nService.Instance["Lobby_AuthOffline"]);
        }
        var ticket = await response.Content.ReadFromJsonAsync<ObserverTicket>(cancellationToken: ct);
        if (ticket is not { Nonce.Length: 32, Signature.Length: 44, TimestampUnixMs: > 0 })
            throw new InvalidDataException(I18nService.Instance["Lobby_BadTicket"]);
        return ticket;
    }

    public static async Task VerifyAsync() => await AuthenticateAsync(CancellationToken.None);

    public static async Task<HttpResponseMessage> MailAsync(string route, byte[] json, string grant, CancellationToken ct)
    {
        if (route is not ("mail/send" or "mail/verify" or "mail/logout" or "mail/username" or "mail/permissions"))
            throw new InvalidOperationException(I18nService.Instance["Zone_BadRequest"]);
        var (token, path) = await AuthenticateAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, Api + route) { Content = new ByteArrayContent(json) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        TimingDevice.Sign(request, route, json, grant);
        var response = await Http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized) File.Delete(path);
        return response;
    }

    public static async Task<HttpResponseMessage> UploadAsync(HttpClient uploader, HttpContent body, string grant, CancellationToken ct)
    {
        var (token, path) = await AuthenticateAsync(ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, Api + "upload") { Content = body };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        TimingDevice.Sign(request, "upload", grant: grant);
        var response = await uploader.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized) File.Delete(path);
        return response;
    }

    public static async Task<byte[]> PreviewAsync(string id, CancellationToken ct)
    {
        if (id.Length != 64 || !id.All(char.IsAsciiHexDigit)) throw new InvalidDataException(I18nService.Instance["Zone_BadId"]);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var route = "preview/" + id;
        for (var attempt = 0; ; attempt++)
        {
            var (token, path) = await AuthenticateAsync(timeout.Token);
            using var request = new HttpRequestMessage(HttpMethod.Get, Api + route);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            TimingDevice.Sign(request, route);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                File.Delete(path);
                if (attempt == 0) continue;
            }
            if (!response.IsSuccessStatusCode)
            {
                if (response.Content.Headers.ContentType?.MediaType == "application/json")
                {
                    var error = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: timeout.Token);
                    if (error.TryGetProperty("error", out var message))
                        throw new InvalidOperationException(message.GetString());
                }
                throw new InvalidOperationException(string.Format(I18nService.Instance["Zone_PreviewHttp"], (int)response.StatusCode));
            }
            return await ReadPreviewAsync(response.Content, timeout.Token);
        }
    }

    // 分块响应没有 Content-Length。按实际读取字节数设上限，避免无界缓冲。
    internal static async Task<byte[]> ReadPreviewAsync(HttpContent content, CancellationToken ct)
    {
        const int max = 256000;
        var length = content.Headers.ContentLength;
        if (!string.Equals(content.Headers.ContentType?.MediaType, "audio/mpeg", StringComparison.OrdinalIgnoreCase)
            || length is < 256 or > max)
            throw new InvalidDataException(I18nService.Instance["Zone_PreviewBad"]);
        await using var stream = await content.ReadAsStreamAsync(ct);
        var buffer = new byte[max + 1];
        var size = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken: ct);
        if (size is < 256 or > max || length.HasValue && size != length.Value)
            throw new InvalidDataException(I18nService.Instance["Zone_PreviewSize"]);
        return buffer[..size];
    }

    private sealed record DirectDownload(string Url, long Size, string Ticket);
    public static async Task<(HttpResponseMessage Response, string? Ticket)> SendAsync(HttpRequestMessage request, string id, CancellationToken ct)
    {
        if (request.RequestUri?.AbsoluteUri != Api + "download/" + id)
            throw new InvalidOperationException(I18nService.Instance["Zone_BadUrl"]);
        var (token, path) = await AuthenticateAsync(ct);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        TimingDevice.Sign(request, "download/" + id);
        var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.PartialContent &&
            response.Content.Headers.ContentType?.MediaType == "application/octet-stream")
            return (response, null); // 本地存储或旧版服务
        DirectDownload? grant;
        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode == HttpStatusCode.Unauthorized) File.Delete(path);
                var error = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
                throw new InvalidOperationException(error.GetProperty("error").GetString());
            }
            grant = await response.Content.ReadFromJsonAsync<DirectDownload>(cancellationToken: ct);
        }
        long start = request.Headers.Range?.Ranges.Single().From ?? 0;
        if (grant == null || grant.Size <= start || grant.Size > 50 * 1024 * 1024 ||
            !Uri.TryCreate(grant.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
            uri.Host != "musetool-timing-1448412421.cos.ap-chengdu.myqcloud.com" ||
            uri.AbsolutePath != $"/charts/{id}.mdm")
            throw new InvalidDataException(I18nService.Instance["Zone_CosUrl"]);

        // 单独创建 COS 请求，不转发游戏会话、设备签名或 If-Range。
        using var direct = new HttpRequestMessage(HttpMethod.Get, uri);
        direct.Headers.Range = new RangeHeaderValue(start, grant.Size - 1);
        HttpResponseMessage file;
        try { file = await Http.SendAsync(direct, HttpCompletionOption.ResponseHeadersRead, ct); }
        catch (HttpRequestException) { throw new IOException(I18nService.Instance["Zone_CosOffline"]); }
        var range = file.Content.Headers.ContentRange;
        if (file.StatusCode == HttpStatusCode.PartialContent && range?.From == start &&
            range.To == grant.Size - 1 && range.Length == grant.Size &&
            file.Content.Headers.ContentLength == grant.Size - start)
            return (file, grant.Ticket);
        file.Dispose();
        throw new IOException(file.StatusCode == HttpStatusCode.Forbidden
            ? I18nService.Instance["Zone_CosAuth"] : string.Format(I18nService.Instance["Zone_CosRange"], (int)file.StatusCode));
    }

    public static async Task ConfirmDownloadAsync(string id, string ticket)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var ct = timeout.Token;
            var (token, _) = await AuthenticateAsync(ct);
            var body = JsonSerializer.SerializeToUtf8Bytes(new { id, ticket });
            using var request = new HttpRequestMessage(HttpMethod.Post, Api + "complete") { Content = new ByteArrayContent(body) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            TimingDevice.Sign(request, "complete", body);
            using var result = await Http.SendAsync(request, ct);
            result.EnsureSuccessStatusCode();
        }
        catch (Exception e)
        {
            // 统计回执发送失败不能影响校验成功的下载，也不要在日志中输出签名链接。
            RuntimeLog.Write("TimingZone", $"下载回执未确认 {id} ({e.GetType().Name})");
        }
    }

    public static async Task<bool> CheckHashAsync(string path, string id, CancellationToken ct)
    {
        return (await ChartDuplicateService.DigestAsync(path, ct)).Equals(id, StringComparison.OrdinalIgnoreCase);
    }
}
