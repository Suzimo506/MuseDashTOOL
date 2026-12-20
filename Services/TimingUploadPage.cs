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
    private int _busy;
    public static event Action? Uploaded;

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
                "/api/upload" or "/api/mail/send" or "/api/mail/verify" or "/api/mail/logout")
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
        var grant = request.Headers["X-Zone-Upload"] ?? "";
        if ((upload || route == "mail/logout") && (grant.Length != 43 ||
            !grant.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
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
            _stop.CancelAfter(Lifetime);
            // 本机临时会话和任意浏览器请求头都不转发
            using var result = upload
                ? await SendFileAsync(request, grant)
                : await SendMailAsync(request, route, route == "mail/logout" ? grant : "");
            if (result.Content.Headers.ContentType?.MediaType != "application/json" ||
                ((int)result.StatusCode != (upload ? 201 : 200) && (int)result.StatusCode < 400))
            {
                await ErrorAsync(response, 502, "上传服务暂不可用，请稍后重试");
                return;
            }
            var data = await result.Content.ReadAsByteArrayAsync(_stop.Token);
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
