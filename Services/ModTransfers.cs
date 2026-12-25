using System.Net;
using System.Net.Sockets;

namespace MdModManager.Services;

internal sealed class ModCatalogChangedException() : IOException(I18nService.Instance["Mod_Unavailable"]);

// 一键安装、启动更新和手动下载共用同一设备额度。仅合并进行中的相同文件，不缓存下载链接。
internal sealed class ModTransfers
{
    internal sealed record Result(byte[] Bytes, long? Count);
    internal sealed class Cooldown(Exception reason, int seconds) : Exception(reason.Message, reason)
    {
        internal int Seconds => seconds;
    }

    private sealed class Pending
    {
        internal readonly CancellationTokenSource Stop = new();
        internal Task<Result> Work = null!;
        internal int Users;
    }

    private readonly Dictionary<string, Pending> _pending = new();
    private readonly Dictionary<string, (long Until, string Reason)> _limited = new();
    private readonly SemaphoreSlim _slots = new(2, 2);

    internal async Task<Result> RunAsync(string sha, Func<CancellationToken, Task<Result>> download, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Pending current;
        lock (_pending)
        {
            if (_limited.TryGetValue(sha, out var limit) && limit.Until > Environment.TickCount64)
            {
                var seconds = Math.Max(1, (limit.Until - Environment.TickCount64 + 999) / 1000);
                throw new InvalidDataException(string.Format(I18nService.Instance["Mods_RetryWait"], limit.Reason, seconds));
            }
            if (!_pending.TryGetValue(sha, out current!))
            {
                current = new Pending();
                _pending.Add(sha, current);
                current.Work = ExecuteAsync(sha, download, current.Stop.Token);
            }
            current.Users++;
        }
        try { return await current.Work.WaitAsync(ct).ConfigureAwait(false); }
        finally
        {
            bool last;
            lock (_pending)
            {
                last = --current.Users == 0;
                if (last) _pending.Remove(sha);
            }
            if (last)
            {
                if (!current.Work.IsCompleted) current.Stop.Cancel();
                current.Stop.Dispose();
            }
        }
    }

    private async Task<Result> ExecuteAsync(string sha, Func<CancellationToken, Task<Result>> download, CancellationToken ct)
    {
        await _slots.WaitAsync(ct).ConfigureAwait(false);
        try { return await download(ct).ConfigureAwait(false); }
        catch (Cooldown ex)
        {
            lock (_pending)
            {
                var now = Environment.TickCount64;
                foreach (var expired in _limited.Where(p => p.Value.Until <= now).Select(p => p.Key).ToArray())
                    _limited.Remove(expired);
                _limited[sha] = (now + ex.Seconds * 1000L, ex.Message);
            }
            throw new InvalidDataException(ex.Message);
        }
        finally { _slots.Release(); }
    }

    internal static HttpClient CreateClient()
    {
        IPAddress? local = null;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(7),
            ConnectCallback = async (context, ct) =>
            {
                // 保留系统代理和系统 TLS 验证。直连时尽量让 COS 走签发链接时的网卡和地址族。
                var endpoint = context.DnsEndPoint;
                bool direct = endpoint.Host.Equals(context.InitialRequestMessage.RequestUri?.Host, StringComparison.OrdinalIgnoreCase);
                if (direct && local != null)
                {
                    var bound = new Socket(local.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        bound.Bind(new IPEndPoint(local, 0));
                        await bound.ConnectAsync(endpoint, ct);
                        return new NetworkStream(bound, ownsSocket: true);
                    }
                    catch (SocketException) { bound.Dispose(); }
                    catch { bound.Dispose(); throw; }
                }
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(endpoint, ct);
                    if (direct && socket.LocalEndPoint is IPEndPoint source)
                        local = source.Address.IsIPv4MappedToIPv6 ? source.Address.MapToIPv4() : source.Address;
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            }
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 2 * 1024 * 1024 };
    }
}
