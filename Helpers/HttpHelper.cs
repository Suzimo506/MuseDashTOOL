using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace MdModManager.Helpers;

public static class HttpHelper
{
    // Only try alternate Cloudflare edges after the system resolver or TCP connection fails.
    // SocketsHttpHandler performs TLS against the original host on the winning stream.
    private static readonly IPAddress[] MdmcEdges = [IPAddress.Parse("104.18.39.141"), IPAddress.Parse("172.67.220.100")];

    private static async Task<NetworkStream> ConnectAsync(EndPoint endpoint, CancellationToken ct)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(endpoint, ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static bool CanRetryMdmc(Uri? uri, DnsEndPoint endpoint) =>
        uri is { Scheme: "https", Port: 443, Host: "api.mdmc.moe" or "cdn.mdmc.moe" } &&
        endpoint.Port == 443 && uri.Host.Equals(endpoint.Host, StringComparison.OrdinalIgnoreCase);

    private static async ValueTask<Stream> OpenConnectionAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var endpoint = context.DnsEndPoint;
        if (!CanRetryMdmc(context.InitialRequestMessage.RequestUri, endpoint))
            return await ConnectAsync(endpoint, ct).ConfigureAwait(false);

        using var direct = CancellationTokenSource.CreateLinkedTokenSource(ct);
        direct.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            return await ConnectAsync(endpoint, direct.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is (SocketException or OperationCanceledException))
        {
            using var race = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var pending = MdmcEdges.Select(ip => ConnectAsync(new IPEndPoint(ip, 443), race.Token)).ToList();
            try
            {
                while (pending.Count > 0)
                {
                    var next = await Task.WhenAny(pending).ConfigureAwait(false);
                    pending.Remove(next);
                    try { return await next.ConfigureAwait(false); }
                    catch (SocketException) when (pending.Count > 0) { }
                }
                throw;
            }
            finally
            {
                race.Cancel();
                foreach (var other in pending)
                {
                    try { (await other.ConfigureAwait(false)).Dispose(); }
                    catch (Exception error) when (error is SocketException or OperationCanceledException) { }
                }
            }
        }
    }

    public static HttpClient CreateOptimizedClient(TimeSpan timeout, TimeSpan? watchdogTimeout = null)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectCallback = OpenConnectionAsync
        };

        handler.PooledConnectionLifetime = TimeSpan.FromMinutes(2);
        handler.PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30);
        handler.ConnectTimeout = TimeSpan.FromSeconds(5);

        var resilientHandler = new ResilientHandler(handler, watchdogTimeout ?? TimeSpan.FromSeconds(10));
        var client = new HttpClient(resilientHandler) 
        { 
            Timeout = timeout,
            DefaultRequestVersion = new Version(2, 0) // 启用 HTTP/2
        };
        
        // 伪装成真实浏览器，避免被 Cloudflare 或 MDMC 防火墙拦截
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/plain, */*");
        client.DefaultRequestHeaders.Add("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
        
        // 补全现代浏览器的特定安全报头 (Sec-Ch-Ua)
        client.DefaultRequestHeaders.Add("Sec-Ch-Ua", "\"Chromium\";v=\"124\", \"Google Chrome\";v=\"124\", \"Not-A.Brand\";v=\"99\"");
        client.DefaultRequestHeaders.Add("Sec-Ch-Ua-Mobile", "?0");
        client.DefaultRequestHeaders.Add("Sec-Ch-Ua-Platform", "\"Windows\"");
        client.DefaultRequestHeaders.Add("Sec-Fetch-Dest", "empty");
        client.DefaultRequestHeaders.Add("Sec-Fetch-Mode", "cors");
        client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-site");

        // 关键：模拟官方网页来源，绕过服务器的来源校验
        client.DefaultRequestHeaders.Add("Referer", "https://mdmc.moe/");
        client.DefaultRequestHeaders.Add("Origin", "https://mdmc.moe");

        return client;
    }

    private sealed class ResilientHandler(HttpMessageHandler innerHandler, TimeSpan watchdogTimeout)
        : DelegatingHandler(innerHandler)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            headerCts.CancelAfter(watchdogTimeout);
            return await base.SendAsync(request, headerCts.Token).ConfigureAwait(false);
        }
    }
}
