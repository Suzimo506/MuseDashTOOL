using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace MdModManager.Services;

internal sealed class TimingUploadPage
{
    private const int MaxBytes = 50 * 1024 * 1024;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);
    private static readonly Lock Gate = new();
    private static TimingUploadPage? _current;
    private static readonly HttpClient Uploader = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(135), MaxResponseContentBufferSize = 16384 };

    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly string _key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    private readonly string _origin;
    private static int _busy;
    public static event Action? Uploaded;
    public static event Action? AccountChanged;
    private sealed record MailSession(string Grant, long Expires, string? Username, bool Remember)
    {
        // 浏览器只接触本机代号，长期凭证留在客户端。
        [System.Text.Json.Serialization.JsonIgnore]
        public string Handle => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Grant)));
    }

    // 邮箱登录独立于 30 分钟的回环 HTTP 服务。所有状态变更均在 Gate 内完成。
    private static MailSession? _login;
    private static string? _loadedPath;
    private static CancellationTokenSource? _expiry;

    public static string? AccountName
    {
        get
        {
            lock (Gate)
                return CurrentLogin() is { } s ? s.Username ?? "待设置用户名" : null;
        }
    }

    private static MailSession? CurrentLogin()
    {
        var path = TimingZoneService.MailSessionPath();
        if (path != _loadedPath)
        {
            _loadedPath = path;
            _login = null;
            if (path != null && File.Exists(path))
            {
                try
                {
                    var data = ProtectedData.Unprotect(File.ReadAllBytes(path),
                        System.Text.Encoding.UTF8.GetBytes(path), DataProtectionScope.CurrentUser);
                    if (JsonSerializer.Deserialize<MailSession>(data) is { Remember: true, Grant.Length: 43 } saved)
                        _login = saved;
                }
                catch (Exception e) when (e is IOException or CryptographicException or JsonException or UnauthorizedAccessException)
                {
                    RuntimeLog.Write("TimingLogin", $"无法恢复本机登录：{e.GetType().Name}");
                }
            }
            ScheduleExpiry();
        }
        if (_login != null && _login.Expires <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            SetLogin(null);
        return _login;
    }

    private static void SetLogin(MailSession? session)
    {
        _login = session;
        ScheduleExpiry();
        if (_loadedPath is not { } path) return;
        try
        {
            if (session?.Remember != true)
            {
                File.Delete(path);
                return;
            }
            var encrypted = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(session),
                System.Text.Encoding.UTF8.GetBytes(path), DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, encrypted);
        }
        catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException)
        {
            RuntimeLog.Write("TimingLogin", $"无法更新本机登录：{e.GetType().Name}");
        }
    }

    private static void ScheduleExpiry()
    {
        _expiry?.Cancel();
        _expiry?.Dispose();
        _expiry = null;
        if (_login is not { } session) return;
        var seconds = session.Expires - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (seconds <= 0) return;
        _expiry = new CancellationTokenSource();
        _ = WatchExpiryAsync(session, _expiry.Token);
    }

    private static async Task WatchExpiryAsync(MailSession session, CancellationToken ct)
    {
        try
        {
            var delay = DateTimeOffset.FromUnixTimeSeconds(session.Expires) - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
        }
        catch (OperationCanceledException) { return; }
        lock (Gate)
        {
            if (ct.IsCancellationRequested || !ReferenceEquals(_login, session)) return;
            SetLogin(null);
        }
        AccountChanged?.Invoke();
    }

    private void UpdateLogin(MailSession? session, string? path)
    {
        lock (Gate)
        {
            if (_current != this || path == null || path != _loadedPath || TimingZoneService.MailSessionPath() != path)
                return;
            SetLogin(session);
        }
        AccountChanged?.Invoke();
    }

    public static string Open()
    {
        lock (Gate)
        {
            var page = _current ??= new TimingUploadPage();
            page._stop.CancelAfter(Lifetime);
            // 片段只交给本机标签页，浏览器不会将它发给服务器
            return page._origin + "/#" + page._key;
        }
    }

    public static async Task LogoutAsync()
    {
        MailSession login;
        lock (Gate)
        {
            if (CurrentLogin() is not { } session) return;
            if (Interlocked.Exchange(ref _busy, 1) != 0)
                throw new InvalidOperationException("上传页正在处理请求，请完成后再退出");
            login = session;
            SetLogin(null);
        }
        try
        {
            AccountChanged?.Invoke();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var result = await TimingZoneService.MailAsync("mail/logout", "{}"u8.ToArray(), login.Grant, timeout.Token);
            result.EnsureSuccessStatusCode();
        }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    public static void Close()
    {
        lock (Gate) _current?._stop.Cancel();
    }

    private TimingUploadPage()
    {
        for (var attempt = 0; ; attempt++)
        {
            _origin = $"http://127.0.0.1:{RandomNumberGenerator.GetInt32(49152, 65536)}";
            _listener.Prefixes.Add(_origin + "/");
            try
            {
                _listener.Start();
                break;
            }
            catch (HttpListenerException)
            {
                _listener.Close();
                if (attempt >= 7) throw;
                _listener = new HttpListener();
            }
        }
        _stop.Token.Register(() =>
        {
            lock (Gate)
            {
                if (_current == this) _current = null;
                _listener.Close();
            }
            AccountChanged?.Invoke();
        });
        _ = ListenAsync();
    }

    private async Task ListenAsync()
    {
        try
        {
            while (_listener.IsListening)
            {
                var context = await _listener.GetContextAsync().ConfigureAwait(false);
                _ = RespondAsync(context);
            }
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { }
        finally { _stop.Cancel(); }
    }

    private async Task RespondAsync(HttpListenerContext context)
    {
        var request = context.Request;
        var response = context.Response;
        try
        {
            response.Headers["Cache-Control"] = "no-store";
            response.Headers["Referrer-Policy"] = "no-referrer";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
            response.Headers["Content-Security-Policy"] =
                "default-src 'self'; img-src 'self' blob:; media-src 'self' blob:; frame-ancestors 'none'; base-uri 'none'; object-src 'none'; form-action 'none'";
            if (!IPAddress.IsLoopback(request.RemoteEndPoint.Address) ||
                request.Headers["Host"] != _origin["http://".Length..])
            {
                response.StatusCode = 403;
                return;
            }

            if (request.HttpMethod == "POST" && request.RawUrl is
                "/api/upload" or "/api/mail/send" or "/api/mail/verify" or "/api/mail/logout" or
                "/api/mail/username" or "/api/mail/permissions" or "/api/mail/session")
            {
                await RelayAsync(request, response);
                return;
            }

            var asset = request.RawUrl switch
            {
                "/" => ("index.html", "text/html; charset=utf-8"),
                "/style.css" => ("style.css", "text/css; charset=utf-8"),
                "/upload.js" => ("upload.js", "text/javascript; charset=utf-8"),
                "/mdm.js" => ("mdm.js", "text/javascript; charset=utf-8"),
                "/logo.png" => ("logo.png", "image/png"),
                _ => default
            };
            if (request.HttpMethod != "GET" || asset.Item1 == null)
            {
                response.StatusCode = 404;
                return;
            }
            using var file = typeof(TimingUploadPage).Assembly.GetManifestResourceStream("MdModManager.TimingWeb." + asset.Item1)
                ?? throw new FileNotFoundException();
            response.ContentType = asset.Item2;
            response.ContentLength64 = file.Length;
            await file.CopyToAsync(response.OutputStream, _stop.Token);
        }
        catch (Exception e) when (e is HttpListenerException or IOException or OperationCanceledException or ObjectDisposedException)
        {
            response.Abort();
            return;
        }
        finally { response.Close(); }
    }

    private async Task RelayAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        if (request.Headers["Origin"] != _origin || request.Headers["X-Mdt-Session"] != _key)
        {
            await ErrorAsync(response, 403, "上传页已失效，请从喵斯兔重新打开");
            return;
        }
        var route = request.RawUrl!["/api/".Length..];
        bool upload = route == "upload";
        var handle = request.Headers["X-Zone-Upload"] ?? "";
        MailSession? login;
        string? path;
        lock (Gate)
        {
            login = CurrentLogin();
            path = _loadedPath;
        }
        var grant = login?.Grant ?? "";
        if (route == "mail/session")
        {
            // 仅持有本机页面凭证的请求可以恢复会话。
            response.ContentType = "application/json";
            var active = login is not null && login.Expires > DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var bytes = active ? JsonSerializer.SerializeToUtf8Bytes(new
                { grant=login!.Handle, expires=login.Expires, username=login.Username }) : "{}"u8.ToArray();
            response.ContentLength64 = bytes.Length;
            await response.OutputStream.WriteAsync(bytes, _stop.Token);
            return;
        }
        bool needsLogin = upload || route is "mail/logout" or "mail/username" or "mail/permissions";
        if (needsLogin && (login == null || login.Handle != handle || login.Expires <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
        {
            await ErrorAsync(response, 403, "请先登录邮箱");
            return;
        }
        if (!upload && (request.ContentLength64 is <= 0 or > 1024 ||
            request.ContentType != "application/json" || request.Headers["Content-Encoding"] != null))
        {
            await ErrorAsync(response, 400, "邮箱登录请求无效");
            return;
        }
        if (request.ContentLength64 is <= 0 or > MaxBytes)
        {
            await ErrorAsync(response, 413, "请选择不超过 50 MB 的谱面");
            return;
        }
        if (upload && (request.ContentType != "application/octet-stream" || request.Headers["Content-Encoding"] != null ||
            request.Headers["X-Mdm-Name"]?.EndsWith(".mdm", StringComparison.OrdinalIgnoreCase) != true))
        {
            await ErrorAsync(response, 415, "只支持 .mdm 文件");
            return;
        }
        if (Interlocked.Exchange(ref _busy, 1) != 0)
        {
            await ErrorAsync(response, 429, "已有谱面正在上传，请稍后重试");
            return;
        }

        try
        {
            lock (Gate)
            {
                if (needsLogin && CurrentLogin()?.Grant != grant) login = null;
            }
            if (needsLogin && login == null)
            {
                await ErrorAsync(response, 403, "账号已退出，请重新登录");
                return;
            }
            _stop.CancelAfter(Lifetime);
            if (route == "mail/logout") UpdateLogin(null, path);
            // 本机临时会话和任意浏览器请求头都不转发
            using var result = upload
                ? await SendFileAsync(request, grant)
                : await SendMailAsync(request, route, needsLogin ? grant : "");
            if (result.Content.Headers.ContentType?.MediaType != "application/json" ||
                ((int)result.StatusCode != (upload ? 201 : 200) && (int)result.StatusCode < 400))
            {
                await ErrorAsync(response, 502, "上传服务暂不可用，请稍后重试");
                return;
            }
            var data = await result.Content.ReadAsByteArrayAsync(_stop.Token);
            if (result.IsSuccessStatusCode && route is ("mail/verify" or "mail/username"))
            {
                using var doc = JsonDocument.Parse(data);
                var root = doc.RootElement;
                var name = root.GetProperty("username").GetString();
                if (route == "mail/verify")
                {
                    var signedIn = new MailSession(root.GetProperty("grant").GetString()!,
                        root.GetProperty("expires").GetInt64(), name,
                        root.TryGetProperty("remember", out var remember) && remember.ValueKind == JsonValueKind.True);
                    UpdateLogin(signedIn, path);
                    data = JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        grant = signedIn.Handle, expires = signedIn.Expires, username = name,
                        canUploadStandard = root.TryGetProperty("canUploadStandard", out var allowed) && allowed.GetBoolean()
                    });
                }
                else UpdateLogin(login! with { Username = name }, path);
            }
            if (needsLogin && result.StatusCode == HttpStatusCode.Forbidden)
                UpdateLogin(null, path);
            if (result.StatusCode == HttpStatusCode.Created)
            {
                try { data = TimingZoneService.SaveReceipt(data); }
                catch (Exception)
                {
                    data = JsonSerializer.SerializeToUtf8Bytes(new { title = "谱面", warning = "上传成功，但未能保存删除凭证，请联系管理员" });
                }
                Uploaded?.Invoke();
            }
            if (result.Headers.TryGetValues("X-Request-Id", out var ids))
                response.Headers["X-Request-Id"] = ids.FirstOrDefault();
            response.StatusCode = (int)result.StatusCode;
            response.ContentType = "application/json";
            response.ContentLength64 = data.Length;
            await response.OutputStream.WriteAsync(data, _stop.Token);
        }
        catch (InvalidOperationException e) { await ErrorAsync(response, 403, e.Message); }
        catch (Exception e) when (e is JsonException or CryptographicException or UnauthorizedAccessException)
        {
            await ErrorAsync(response, 503, "无法完成账号验证，请重新打开上传页");
        }
        catch (HttpRequestException) { await ErrorAsync(response, 502, "无法连接上传服务，请稍后重试"); }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
        {
            await ErrorAsync(response, 504, "上传超时，请稍后重试");
        }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    private async Task<HttpResponseMessage> SendFileAsync(HttpListenerRequest request, string grant)
    {
        using var body = new StreamContent(request.InputStream);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        body.Headers.ContentLength = request.ContentLength64;
        body.Headers.Add("X-Mdm-Name", "chart.mdm");
        return await TimingZoneService.UploadAsync(Uploader, body, grant, _stop.Token);
    }

    private async Task<HttpResponseMessage> SendMailAsync(HttpListenerRequest request, string route, string grant)
    {
        var json = new byte[(int)request.ContentLength64];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await request.InputStream.ReadExactlyAsync(json, timeout.Token);
        return await TimingZoneService.MailAsync(route, json, grant, _stop.Token);
    }

    private static Task ErrorAsync(HttpListenerResponse response, int status, string error)
    {
        response.StatusCode = status;
        response.ContentType = "application/json";
        return JsonSerializer.SerializeAsync(response.OutputStream, new { error });
    }
}
