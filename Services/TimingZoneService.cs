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

    public static string Website => Root.Length > 0 ? Root : throw new InvalidOperationException("喵斯兔专区尚未开放");
    private static string Api => Website + "api/";

    public static async Task<(IList<TimingZoneChart> charts, int totalPages, bool transfersEnabled, bool uploadEnabled)> FetchAsync(int page, string query, CancellationToken ct)
    {
        var result = await Http.GetFromJsonAsync<ChartPage>(
            $"{Api}charts?page={page}&q={Uri.EscapeDataString(query)}", ct)
            ?? throw new InvalidDataException("专区数据无效");
        foreach (var chart in result.Charts)
        {
            if (chart.Id.Length != 64 || !chart.Id.All(char.IsAsciiHexDigit))
                throw new InvalidDataException("谱面编号无效");
            chart.CustomCoverUrl = Api + "cover/" + chart.Id;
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
            throw new InvalidDataException("上传回执无效");
        var path = SessionPath("owner:" + id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, ProtectedData.Protect(Encoding.UTF8.GetBytes(receipt), null, DataProtectionScope.CurrentUser));
        return JsonSerializer.SerializeToUtf8Bytes(new { id, title = chart.GetProperty("title").GetString() });
    }

    public static async Task WithdrawAsync(TimingZoneChart chart)
    {
        if (!chart.IsOwnUpload || chart.Id.Length != 64 || !chart.Id.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("缺少上传凭证");
        var path = SessionPath("owner:" + chart.Id);
        var token = ProtectedData.Unprotect(await File.ReadAllBytesAsync(path), null, DataProtectionScope.CurrentUser);
        using var request = new HttpRequestMessage(HttpMethod.Delete, Api + "charts/" + chart.Id);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Encoding.UTF8.GetString(token));
        using var response = await Http.SendAsync(request);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(response.StatusCode == HttpStatusCode.Forbidden
                ? "谱面已下架或上传凭证无效，请刷新列表" : "未能下架谱面，请稍后重试");
    }

    private static string SessionPath(string uid)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Website + uid)));
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MuseDashTOOL", "Timing", id + ".bin");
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
                throw new InvalidOperationException("请先在喵斯快跑中登录账号，专区不支持手填 UID");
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
                throw new InvalidOperationException($"首次验证需要临时将游戏昵称改为 {code}，等待公开档案同步后在 24 小时内重试。验证成功后可改回原名。请先确认游戏改名限制和费用。");
            }
            if (!response.IsSuccessStatusCode)
            {
                var hint = session is { Code.Length: > 0 } && response.StatusCode == HttpStatusCode.Forbidden
                    ? $"。当前验证码为 {session.Code}" : "";
                throw new InvalidOperationException(data.GetProperty("error").GetString() + hint);
            }
            var token = data.GetProperty("token").GetString()!;
            Save(path, new(token, data.GetProperty("expires").GetInt64(), "", ""));
            return (token, path);
        }
        finally { LoginLock.Release(); }
    }

    public static async Task VerifyAsync() => await AuthenticateAsync(CancellationToken.None);

    public static async Task<HttpResponseMessage> MailAsync(string route, byte[] json, string grant, CancellationToken ct)
    {
        if (route is not ("mail/send" or "mail/verify" or "mail/logout"))
            throw new InvalidOperationException("无效的验证请求");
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

    public static async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, string id, CancellationToken ct)
    {
        if (request.RequestUri?.AbsoluteUri != Api + "download/" + id)
            throw new InvalidOperationException("专区下载地址异常");
        var (token, path) = await AuthenticateAsync(ct);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        TimingDevice.Sign(request, "download/" + id);
        var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.PartialContent) return response;
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized) File.Delete(path);
            var error = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            throw new InvalidOperationException(error.GetProperty("error").GetString());
        }
    }

    public static async Task<bool> CheckHashAsync(string path, string id, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash).Equals(id, StringComparison.OrdinalIgnoreCase);
    }
}
