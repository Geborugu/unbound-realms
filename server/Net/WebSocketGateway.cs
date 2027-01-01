using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;

namespace SandboxMmo.Server.Net;

public sealed record InboundClientMessage(ulong EntityId, ushort Op, uint Seq, JsonElement Data);
public sealed record JoinedPlayerEvent(ulong EntityId, string? AccountKey, string? DisplayName);
public sealed record LeftPlayerEvent(ulong EntityId, string? AccountKey);

public sealed class ClientSession
{
    public ulong EntityId { get; }
    public WebSocket Socket { get; }
    public Channel<byte[]> Outbound { get; } = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.DropOldest });

    public ClientSession(ulong entityId, WebSocket socket)
    {
        EntityId = entityId;
        Socket = socket;
    }

    public void Enqueue(byte[] frame) => Outbound.Writer.TryWrite(frame);
}

public sealed class WebSocketGateway
{
    private readonly ConcurrentDictionary<ulong, ClientSession> _sessions = new();
    private readonly ConcurrentDictionary<string, ulong> _accountEntityIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<InboundClientMessage> _inboundQueue = new();
    private readonly ConcurrentQueue<JoinedPlayerEvent> _joinedPlayers = new();
    private readonly ConcurrentQueue<LeftPlayerEvent> _leftPlayers = new();
    private readonly IPacketSerializer _serializer;
    private long _nextEntityId = 1000;
    private int _serverSeq;

    public WebSocketGateway(IPacketSerializer serializer)
    {
        _serializer = serializer;
    }

    public int ConnectedSessionCount => _sessions.Count;

    public ulong AllocateEntityId() => (ulong)Interlocked.Increment(ref _nextEntityId);

    public void RegisterPersistedAccount(string accountKey, ulong entityId)
    {
        if (string.IsNullOrWhiteSpace(accountKey) || entityId == 0) return;
        _accountEntityIds[accountKey] = entityId;
        EnsureNextEntityIdAbove(entityId);
    }

    public void EnsureNextEntityIdAbove(ulong minId)
    {
        long target = (long)minId;
        while (true)
        {
            long current = Interlocked.Read(ref _nextEntityId);
            if (current >= target) return;
            if (Interlocked.CompareExchange(ref _nextEntityId, target, current) == current) return;
        }
    }

    public void ClearPersistedAccounts() => _accountEntityIds.Clear();

    public bool IsSessionOnline(ulong entityId) => _sessions.ContainsKey(entityId);

    public bool TryDequeueJoined(out JoinedPlayerEvent? ev) => _joinedPlayers.TryDequeue(out ev);
    public bool TryDequeueLeft(out LeftPlayerEvent? ev) => _leftPlayers.TryDequeue(out ev);
    public bool TryDequeueInbound(out InboundClientMessage? msg) => _inboundQueue.TryDequeue(out msg);

    public void SendTo(ulong entityId, ushort op, uint tick, object payload)
    {
        if (!_sessions.TryGetValue(entityId, out var session)) return;
        uint seq = (uint)Interlocked.Increment(ref _serverSeq);
        var bytes = _serializer.Serialize(new PacketEnvelope(op, tick, seq, payload));
        session.Enqueue(bytes);
    }

    public void Broadcast(ushort op, uint tick, object payload)
    {
        if (_sessions.IsEmpty) return;
        uint seq = (uint)Interlocked.Increment(ref _serverSeq);
        var bytes = _serializer.Serialize(new PacketEnvelope(op, tick, seq, payload));
        foreach (var session in _sessions.Values)
        {
            session.Enqueue(bytes);
        }
    }

    public async Task HandleConnectionAsync(WebSocket socket, CancellationToken ct, string? rawAccountKey = null, string? rawDisplayName = null)
    {
        string? accountKey = SanitizeAccountKey(rawAccountKey);
        string? displayName = SanitizeDisplayName(rawDisplayName);

        ulong entityId = accountKey is not null
            ? _accountEntityIds.GetOrAdd(accountKey, _ => AllocateEntityId())
            : AllocateEntityId();

        var session = new ClientSession(entityId, socket);
        if (_sessions.TryGetValue(entityId, out var oldSession))
        {
            oldSession.Outbound.Writer.TryComplete();
            try { oldSession.Socket.Abort(); } catch { }
        }
        _sessions[entityId] = session;
        _joinedPlayers.Enqueue(new JoinedPlayerEvent(entityId, accountKey, displayName));

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sendTask = PumpOutboundAsync(session, linkedCts.Token);

        try
        {
            var buffer = new byte[16 * 1024];
            using var ms = new MemoryStream();

            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                ms.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer, ct);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }
                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage && ms.Length < 64 * 1024);

                var parsed = _serializer.DeserializeInbound(ms.GetBuffer().AsSpan(0, (int)ms.Length));
                if (parsed is { } msg)
                {
                    _inboundQueue.Enqueue(new InboundClientMessage(entityId, msg.Op, msg.Seq, msg.Data));
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        finally
        {
            linkedCts.Cancel();
            session.Outbound.Writer.TryComplete();

            // Only emit leave if this closing socket is still the active session for entityId (prevents rapid-reconnect race!)
            bool wasActive = _sessions.TryRemove(new KeyValuePair<ulong, ClientSession>(entityId, session));
            if (wasActive)
            {
                _leftPlayers.Enqueue(new LeftPlayerEvent(entityId, accountKey));
            }

            try { await sendTask; } catch { }
            if (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseReceived)
            {
                try
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                }
                catch { }
            }
        }
    }

    private static string? SanitizeAccountKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var chars = raw.Trim().Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').Take(40).ToArray();
        return chars.Length > 0 ? new string(chars) : null;
    }

    private static string? SanitizeDisplayName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string trimmed = raw.Trim();
        return trimmed.Length > 20 ? trimmed[..20] : trimmed;
    }

    private static async Task PumpOutboundAsync(ClientSession session, CancellationToken ct)
    {
        try
        {
            await foreach (var frame in session.Outbound.Reader.ReadAllAsync(ct))
            {
                if (session.Socket.State != WebSocketState.Open) break;
                await session.Socket.SendAsync(frame, WebSocketMessageType.Text, true, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
    }
}
