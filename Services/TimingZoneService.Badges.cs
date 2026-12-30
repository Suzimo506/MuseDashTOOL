using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text.Json;

namespace MdModManager.Services;

internal sealed record BadgeSnapshot(int Unread, string[] Roles, string[] Pending);

internal static partial class TimingZoneService
{
    private static readonly HttpMessageInvoker BadgeTransport = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    });

    internal static async Task WatchBadgesAsync(int session, Action<BadgeSnapshot> apply, CancellationToken ct)
    {
        const string route = "notifications";
        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(25);
        socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(15);
        socket.Options.CollectHttpResponseDetails = true;
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(ct);
        opening.CancelAfter(TimeSpan.FromSeconds(15));
        var (token, path) = await AuthenticateAsync(opening.Token);
        var grant = TimingUploadPage.DownloadGrant;
        if (session != TimingUploadPage.SessionVersion || grant.Length == 0) return;
        using var signed = new HttpRequestMessage(HttpMethod.Get, Api + route);
        signed.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        TimingDevice.Sign(signed, route, grant: grant);
        signed.Headers.Add("X-Zone-Launch", TimingDevice.LaunchId);
        foreach (var h in signed.Headers)
            socket.Options.SetRequestHeader(h.Key, h.Value.Single());
        var uri = new UriBuilder(signed.RequestUri!) { Scheme = signed.RequestUri!.Scheme == "https" ? "wss" : "ws" };
        try
        {
            await socket.ConnectAsync(uri.Uri, BadgeTransport, opening.Token);
        }
        catch (WebSocketException) when (socket.HttpStatusCode == HttpStatusCode.Unauthorized)
        {
            await LoginLock.WaitAsync(ct);
            try { if (Read(path)?.Token == token) File.Delete(path); }
            finally { LoginLock.Release(); }
            throw;
        }
        var buffer = new byte[2048];
        var first = true;
        while (!ct.IsCancellationRequested)
        {
            var snapshot = await ReceiveBadgeAsync(socket, buffer, first ? opening.Token : ct);
            if (snapshot == null || ct.IsCancellationRequested || session != TimingUploadPage.SessionVersion) return;
            first = false;
            apply(snapshot);
        }
    }

    internal static async Task<BadgeSnapshot?> ReceiveBadgeAsync(WebSocket socket, byte[] buffer, CancellationToken ct)
    {
        var length = 0;
        while (true)
        {
            var frame = await socket.ReceiveAsync(buffer.AsMemory(length), ct);
            if (frame.MessageType == WebSocketMessageType.Close)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token);
                return null;
            }
            if (frame.MessageType != WebSocketMessageType.Text) throw new InvalidDataException();
            length += frame.Count;
            if (frame.EndOfMessage) break;
            if (length >= buffer.Length) throw new InvalidDataException();
        }
        var data = JsonSerializer.Deserialize<BadgeSnapshot>(buffer.AsSpan(0, length), JsonSerializerOptions.Web);
        if (data is not { Unread: >= 0, Roles: not null, Pending: not null }) throw new InvalidDataException();
        return data;
    }
}
