using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using MDEN.Protocol;
using MDEN.Protocol.Envelopes;
using MDEN.Protocol.Messages.Mdt;
using MDEN.Protocol.Messages.Player;
using MdModManager.Models;

namespace MdModManager.Services;

public interface IEnsembleLobbyService : IDisposable
{
    event Action<string, MdtLobbySnapshot>? SnapshotReceived;
    event Action<string, int, MdtChatMessageEntry>? ChatReceived;
    event Action<string, int, MdtViewerChatMessageEntry>? ViewerChatReceived;
    event Action<string, string, bool>? NodeStatusChanged;
    Task<IReadOnlyList<EnsembleLobbyNodeConfig>> GetNodesAsync(CancellationToken ct);
    Task ConnectAsync(EnsembleLobbyNodeConfig node, string uid, CancellationToken ct);
    Task<MdtChatResponse> SendPhraseAsync(string nodeId, int lobbyId, int phraseIndex, CancellationToken ct);
    Task<MdtViewerChatResponse> SendViewerChatAsync(string nodeId, int lobbyId, string message, CancellationToken ct);
    Task WatchLobbyAsync(string nodeId, int? lobbyId, CancellationToken ct);
    Task<string?> GetAvatarAsync(string nodeId, int roomId, string uid, string name, CancellationToken ct);
    Task DisconnectAllAsync();
}

public sealed class EnsembleLobbyService : IEnsembleLobbyService
{
    private static readonly EnsembleLobbyNodeConfig[] OfficialNodes =
    {
        new() { Id = "official-chengdu", Name = "成都", Address = "42.193.20.197:10423" }
    };

    private readonly ConcurrentDictionary<string, NodeConnection> _connections = new();

    public event Action<string, MdtLobbySnapshot>? SnapshotReceived;
    public event Action<string, int, MdtChatMessageEntry>? ChatReceived;
    public event Action<string, int, MdtViewerChatMessageEntry>? ViewerChatReceived;
    public event Action<string, string, bool>? NodeStatusChanged;

    public EnsembleLobbyService(IConfigService configService)
    {
    }

    public Task<IReadOnlyList<EnsembleLobbyNodeConfig>> GetNodesAsync(CancellationToken ct)
    {
        return Task.FromResult<IReadOnlyList<EnsembleLobbyNodeConfig>>(GetOfficialNodes());
    }

    public async Task ConnectAsync(EnsembleLobbyNodeConfig node, string uid, CancellationToken ct)
    {
        if (node == null || string.IsNullOrWhiteSpace(node.Address)) return;

        var key = GetNodeKey(node);
        if (_connections.TryGetValue(key, out var existing) && existing.IsConnected)
        {
            return;
        }

        await RemoveConnectionAsync(key).ConfigureAwait(false);
        NodeStatusChanged?.Invoke(key, "连接中", false);

        var endpoint = ParseEndpoint(node.Address);
        var normalizedUid = MdtIdentity.NormalizeUid(uid);
        var senderName = MdtIdentity.GenerateNameFromUid(normalizedUid);
        var connection = new NodeConnection(key, node, senderName, DispatchPush, OnConnectionClosed);
        _connections[key] = connection;

        try
        {
            // 没有游戏账号时只旁观。互动凭证由服务端按当前账号签发，每次连接单独申请。
            var ticket = normalizedUid.Length == 0 ? null :
                await TimingZoneService.GetObserverTicketAsync(normalizedUid, ct).ConfigureAwait(false);
            await connection.ConnectAsync(endpoint.Host, endpoint.Port, ct).ConfigureAwait(false);
            connection.StartReceiveLoop();

            var observed = await connection.SendRequestAsync<MdtObserveRequest, MdtObserveResponse>(
                OpCodes.MdtObserveReq,
                new MdtObserveRequest
                {
                    SupportsLobbySummaries = true,
                    SupportsLobbyAvatars = true,
                    SupportsSnapshotDeltas = true,
                    Uid = normalizedUid,
                    ClientName = senderName,
                    TimestampUnixMs = ticket?.TimestampUnixMs ?? 0,
                    Nonce = ticket?.Nonce ?? string.Empty,
                    Signature = ticket?.Signature ?? string.Empty
                },
                ct).ConfigureAwait(false);

            NodeStatusChanged?.Invoke(key, "已连接", true);

            if (observed?.SupportsSnapshotDeltas == true) return;

            var snapshot = await connection.SendRequestAsync<MdtGetLobbySnapshotRequest, MdtGetLobbySnapshotResponse>(
                OpCodes.MdtGetLobbySnapshotReq,
                new MdtGetLobbySnapshotRequest(),
                ct).ConfigureAwait(false);

            if (snapshot?.Snapshot != null)
            {
                SnapshotReceived?.Invoke(key, snapshot.Snapshot);
            }

        }
        catch (Exception ex)
        {
            NodeStatusChanged?.Invoke(key, $"连接失败：{ex.Message}", false);
            await RemoveConnectionAsync(key).ConfigureAwait(false);
        }
    }

    public async Task<MdtChatResponse> SendPhraseAsync(string nodeId, int lobbyId, int phraseIndex, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(TimingUploadPage.Username))
            throw new InvalidOperationException(L("OnlineLobby_LoginToChat"));

        if (!_connections.TryGetValue(nodeId, out var connection) || !connection.IsConnected)
        {
            throw new InvalidOperationException(L("OnlineLobby_NodeNotConnected"));
        }

        return await connection.SendRequestAsync<MdtChatRequest, MdtChatResponse>(
            OpCodes.MdtChatReq,
            new MdtChatRequest
            {
                LobbyId = lobbyId,
                SenderName = connection.SenderName,
                PhraseIndex = phraseIndex
            },
            ct).ConfigureAwait(false) ?? throw new InvalidOperationException(L("OnlineLobby_EmptyServerResponse"));
    }

    public async Task<MdtViewerChatResponse> SendViewerChatAsync(string nodeId, int lobbyId, string message, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(TimingUploadPage.Username))
            throw new InvalidOperationException(L("OnlineLobby_LoginToChat"));

        if (!_connections.TryGetValue(nodeId, out var connection) || !connection.IsConnected)
        {
            throw new InvalidOperationException(L("OnlineLobby_NodeNotConnected"));
        }

        return await connection.SendRequestAsync<MdtViewerChatRequest, MdtViewerChatResponse>(
            OpCodes.MdtViewerChatReq,
            new MdtViewerChatRequest
            {
                LobbyId = lobbyId,
                SenderName = connection.SenderName,
                Message = message
            },
            ct).ConfigureAwait(false) ?? throw new InvalidOperationException(L("OnlineLobby_EmptyServerResponse"));
    }

    public async Task WatchLobbyAsync(string nodeId, int? lobbyId, CancellationToken ct)
    {
        if (!_connections.TryGetValue(nodeId, out var connection) || !connection.IsConnected)
        {
            return;
        }

        await connection.SendRequestAsync<MdtWatchLobbyRequest, MdtWatchLobbyResponse>(
            OpCodes.MdtWatchLobbyReq,
            new MdtWatchLobbyRequest { LobbyId = lobbyId },
            ct).ConfigureAwait(false);
    }

    public async Task<string?> GetAvatarAsync(string nodeId, int roomId, string uid, string name, CancellationToken ct)
    {
        if (!_connections.TryGetValue(nodeId, out var connection) || !connection.IsConnected ||
            connection.SnapshotBaseline?.Lobbies?.FirstOrDefault(room => room.Id == roomId)?
                .Players?.Any(p => p.Uid == uid && p.AvatarName == name) != true) return null;

        var reply = await connection.SendRequestAsync<GetPlayerRequest, GetPlayerResponse>(
            OpCodes.GetPlayerReq, new GetPlayerRequest
            {
                TargetUid = uid, AvatarOnly = true, IncludeAvatarData = true, IncludePrivateData = false,
                KnownVersion = name
            }, ct).ConfigureAwait(false);
        return reply?.Uid == uid && reply.AvatarName == name ? reply.AvatarData : null;
    }

    public async Task DisconnectAllAsync()
    {
        var keys = _connections.Keys.ToArray();
        foreach (var key in keys)
        {
            await RemoveConnectionAsync(key).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        _ = DisconnectAllAsync();
    }

    private async Task RemoveConnectionAsync(string key)
    {
        if (!_connections.TryRemove(key, out var connection)) return;

        await connection.DisposeAsync().ConfigureAwait(false);
        NodeStatusChanged?.Invoke(key, "未连接", false);
    }

    private void DispatchPush(string nodeId, ushort opCode, JsonElement payload)
    {
        try
        {
            if (opCode == OpCodes.MdtLobbySnapshotPush)
            {
                var push = payload.Deserialize(EnsembleProtocolJsonContext.Default.MdtLobbySnapshotPush);
                if (push?.Snapshot != null)
                {
                    if (_connections.TryGetValue(nodeId, out var connection))
                    {
                        connection.SnapshotBaseline = push.Snapshot;
                        connection.SnapshotRevision = push.Revision;
                        connection.SnapshotResyncRequested = false;
                    }
                    SnapshotReceived?.Invoke(nodeId, MdtSnapshotCodec.ExpandPlaylistOwners(push.Snapshot));
                }
                else if (push?.Delta != null && _connections.TryGetValue(nodeId, out var connection))
                {
                    if (connection.SnapshotBaseline != null &&
                        MdtSnapshotCodec.TryApply(connection.SnapshotBaseline, connection.SnapshotRevision,
                        push.Delta, out var snapshot))
                    {
                        connection.SnapshotBaseline = snapshot;
                        connection.SnapshotRevision = push.Delta.Revision;
                        SnapshotReceived?.Invoke(nodeId, MdtSnapshotCodec.ExpandPlaylistOwners(snapshot));
                    }
                    else if (!connection.SnapshotResyncRequested)
                    {
                        connection.SnapshotResyncRequested = true;
                        _ = RequestSnapshotResyncAsync(connection);
                    }
                }
            }
            else if (opCode == OpCodes.MdtChatPush)
            {
                var push = payload.Deserialize(EnsembleProtocolJsonContext.Default.MdtChatPush);
                if (push?.Message != null)
                {
                    ChatReceived?.Invoke(nodeId, push.LobbyId, push.Message);
                }
            }
            else if (opCode == OpCodes.MdtViewerChatPush)
            {
                var push = payload.Deserialize(EnsembleProtocolJsonContext.Default.MdtViewerChatPush);
                if (push?.Message != null)
                {
                    ViewerChatReceived?.Invoke(nodeId, push.LobbyId, push.Message);
                }
            }
        }
        catch (Exception ex)
        {
            RuntimeLog.Write("EnsembleLobbyService", $"解析推送失败 {opCode}: {ex.Message}");
        }
    }

    private void OnConnectionClosed(string nodeId, string reason)
    {
        NodeStatusChanged?.Invoke(nodeId, reason, false);
        _connections.TryRemove(nodeId, out _);
    }

    private static async Task RequestSnapshotResyncAsync(NodeConnection connection)
    {
        try
        {
            await connection.SendRequestAsync<MdtGetLobbySnapshotRequest, MdtGetLobbySnapshotResponse>(
                OpCodes.MdtGetLobbySnapshotReq, new MdtGetLobbySnapshotRequest { ResetDelta = true },
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            connection.SnapshotResyncRequested = false;
            RuntimeLog.Write("EnsembleLobbyService", $"补全快照失败: {ex.Message}");
        }
    }

    private static string GetNodeKey(EnsembleLobbyNodeConfig node)
    {
        if (!string.IsNullOrWhiteSpace(node.Id)) return node.Id.Trim();
        return node.Address.Trim();
    }

    private static (string Host, int Port) ParseEndpoint(string address)
    {
        var parts = address.Trim().Split(':', 2);
        var host = parts[0].Trim();
        var port = 10423;
        if (parts.Length > 1 && int.TryParse(parts[1], out var parsedPort))
        {
            port = parsedPort;
        }

        if (string.IsNullOrWhiteSpace(host))
        {
            throw new InvalidOperationException(L("OnlineLobby_InvalidNodeAddress"));
        }

        return (host, port);
    }

    private static IReadOnlyList<EnsembleLobbyNodeConfig> GetOfficialNodes()
    {
        return OfficialNodes
            .Select(CloneNode)
            .ToArray();
    }

    private static EnsembleLobbyNodeConfig CloneNode(EnsembleLobbyNodeConfig node)
    {
        return new EnsembleLobbyNodeConfig
        {
            Id = node.Id,
            Name = node.Name,
            Address = node.Address,
            IsFallback = node.IsFallback
        };
    }

    private sealed class NodeConnection : IAsyncDisposable
    {
        private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(15);
        private readonly string _nodeId;
        private readonly EnsembleLobbyNodeConfig _node;
        private readonly Action<string, ushort, JsonElement> _pushHandler;
        private readonly Action<string, string> _closedHandler;
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly ConcurrentDictionary<uint, PendingRequest> _pendingRequests = new();
        private TcpClient? _client;
        private NetworkStream? _stream;
        private CancellationTokenSource? _receiveCts;
        private CancellationTokenSource? _heartbeatCts;
        private uint _nextReqId;
        private bool _disposed;

        public NodeConnection(
            string nodeId,
            EnsembleLobbyNodeConfig node,
            string senderName,
            Action<string, ushort, JsonElement> pushHandler,
            Action<string, string> closedHandler)
        {
            _nodeId = nodeId;
            _node = node;
            SenderName = senderName;
            _pushHandler = pushHandler;
            _closedHandler = closedHandler;
        }

        public string SenderName { get; }
        public MdtLobbySnapshot? SnapshotBaseline { get; set; }
        public long SnapshotRevision { get; set; }
        public bool SnapshotResyncRequested { get; set; }
        public bool IsConnected => _client?.Connected == true && _stream != null && !_disposed;

        public async Task ConnectAsync(string host, int port, CancellationToken ct)
        {
            _client = new TcpClient();
            await _client.ConnectAsync(host, port, ct).ConfigureAwait(false);
            _stream = _client.GetStream();
        }

        public void StartReceiveLoop()
        {
            _receiveCts?.Cancel();
            _heartbeatCts?.Cancel();
            _receiveCts = new CancellationTokenSource();
            _heartbeatCts = new CancellationTokenSource();
            _ = ReceiveLoopAsync(_receiveCts.Token);
            _ = HeartbeatLoopAsync(_heartbeatCts.Token);
        }

        public async Task<TResp?> SendRequestAsync<TReq, TResp>(ushort opCode, TReq request, CancellationToken ct)
        {
            if (_stream == null) throw new InvalidOperationException(L("OnlineLobby_NodeNotConnected"));

            var reqId = Interlocked.Increment(ref _nextReqId);
            if (reqId == 0) reqId = Interlocked.Increment(ref _nextReqId);

            var pending = new PendingRequest(typeof(TResp));
            _pendingRequests[reqId] = pending;

            try
            {
                await SendAsync(new ClientEnvelope
                {
                    Op = opCode,
                    ReqId = reqId,
                    Payload = request!
                }, ct).ConfigureAwait(false);

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
                using var registration = timeoutCts.Token.Register(() =>
                {
                    if (_pendingRequests.TryRemove(reqId, out var removed))
                    {
                        removed.TrySetException(new TimeoutException(L("OnlineLobby_RequestTimeout")));
                    }
                });

                var result = await pending.Task.ConfigureAwait(false);
                return result == null ? default : (TResp)result;
            }
            finally
            {
                _pendingRequests.TryRemove(reqId, out _);
            }
        }

        private async Task SendAsync(ClientEnvelope envelope, CancellationToken ct)
        {
            if (_stream == null) throw new InvalidOperationException(L("OnlineLobby_NodeNotConnected"));

            var payload = JsonSerializer.SerializeToUtf8Bytes(envelope, ProtocolJson.Options);
            var header = BitConverter.GetBytes(payload.Length);

            await _sendLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // A card leaving the viewport must not interrupt a partially written frame.
                ct.ThrowIfCancellationRequested();
                var lifetime = envelope.Op == OpCodes.GetPlayerReq ? _receiveCts?.Token ?? ct : ct;
                await _stream.WriteAsync(header, lifetime).ConfigureAwait(false);
                await _stream.WriteAsync(payload, lifetime).ConfigureAwait(false);
                await _stream.FlushAsync(lifetime).ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        private async Task ReceiveLoopAsync(CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested && _stream != null)
                {
                    var envelope = await ReadEnvelopeAsync(_stream, ct).ConfigureAwait(false);
                    if (envelope == null) break;

                    if (envelope.ReqId.HasValue)
                    {
                        HandleResponse(envelope);
                    }
                    else if (envelope.Payload is JsonElement payload)
                    {
                        _pushHandler(_nodeId, envelope.Op, payload);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                RuntimeLog.Write("EnsembleLobbyService", $"{_node.Name} 接收失败 {ex.Message}");
            }
            finally
            {
                var shouldNotify = !_disposed;
                await DisposeAsync().ConfigureAwait(false);
                if (shouldNotify)
                {
                    _closedHandler(_nodeId, "已断开");
                }
            }
        }

        private async Task HeartbeatLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && !_disposed)
            {
                try
                {
                    await Task.Delay(HeartbeatInterval, ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested || _disposed || _stream == null) return;

                    await SendAsync(new ClientEnvelope { Op = OpCodes.Ping }, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    RuntimeLog.Write("EnsembleLobbyService", $"{_node.Name} 心跳失败 {ex.Message}");
                    var shouldNotify = !_disposed;
                    await DisposeAsync().ConfigureAwait(false);
                    if (shouldNotify)
                    {
                        _closedHandler(_nodeId, "已断开");
                    }
                    return;
                }
            }
        }

        private void HandleResponse(ServerEnvelope envelope)
        {
            if (!envelope.ReqId.HasValue) return;
            if (!_pendingRequests.TryRemove(envelope.ReqId.Value, out var pending)) return;

            if (!envelope.Success)
            {
                pending.TrySetException(new InvalidOperationException(ReadReason(envelope.Payload)));
                return;
            }

            try
            {
                if (pending.ResponseType == typeof(object) || envelope.Payload == null)
                {
                    pending.TrySetResult(null);
                    return;
                }

                if (envelope.Payload is JsonElement element)
                {
                    pending.TrySetResult(element.Deserialize(pending.ResponseType, ProtocolJson.Options));
                    return;
                }

                pending.TrySetResult(envelope.Payload);
            }
            catch (Exception ex)
            {
                pending.TrySetException(ex);
            }
        }

        private static async Task<ServerEnvelope?> ReadEnvelopeAsync(NetworkStream stream, CancellationToken ct)
        {
            var header = new byte[4];
            if (!await ReadExactAsync(stream, header, ct).ConfigureAwait(false)) return null;

            var length = BitConverter.ToInt32(header, 0);
            if (length <= 0 || length > 4 * 1024 * 1024)
            {
                throw new InvalidOperationException(L("OnlineLobby_InvalidPacketLength"));
            }

            var payload = new byte[length];
            if (!await ReadExactAsync(stream, payload, ct).ConfigureAwait(false)) return null;

            return JsonSerializer.Deserialize<ServerEnvelope>(payload, ProtocolJson.Options);
        }

        private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken ct)
        {
            var offset = 0;
            while (offset < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
                if (read == 0) return false;
                offset += read;
            }

            return true;
        }

        private static string ReadReason(object? payload)
        {
            if (payload is JsonElement element && element.TryGetProperty("Reason", out var reason))
            {
                return reason.GetString() ?? L("OnlineLobby_RequestFailed");
            }

            return L("OnlineLobby_RequestFailed");
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            try { _receiveCts?.Cancel(); } catch { }
            try { _heartbeatCts?.Cancel(); } catch { }
            try { _stream?.Close(); } catch { }
            try { _client?.Close(); } catch { }
            _sendLock.Dispose();
            _receiveCts?.Dispose();
            _heartbeatCts?.Dispose();

            foreach (var pending in _pendingRequests.Values)
            {
                pending.TrySetException(new InvalidOperationException(L("OnlineLobby_ConnectionClosed")));
            }

            _pendingRequests.Clear();
            await Task.CompletedTask.ConfigureAwait(false);
        }

        private sealed class PendingRequest
        {
            private readonly TaskCompletionSource<object?> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public PendingRequest(Type responseType)
            {
                ResponseType = responseType;
            }

            public Type ResponseType { get; }
            public Task<object?> Task => _tcs.Task;
            public void TrySetResult(object? result) => _tcs.TrySetResult(result);
            public void TrySetException(Exception ex) => _tcs.TrySetException(ex);
        }
    }

    private static string L(string key) => I18nService.Instance[key];
}

[JsonSerializable(typeof(ClientEnvelope))]
[JsonSerializable(typeof(ServerEnvelope))]
[JsonSerializable(typeof(MdtLobbySnapshotPush))]
[JsonSerializable(typeof(MdtChatPush))]
[JsonSerializable(typeof(MdtViewerChatPush))]
[JsonSerializable(typeof(MdtWatchLobbyRequest))]
[JsonSerializable(typeof(MdtWatchLobbyResponse))]
[JsonSerializable(typeof(MdtViewerChatRequest))]
[JsonSerializable(typeof(MdtViewerChatResponse))]
internal partial class EnsembleProtocolJsonContext : JsonSerializerContext { }
