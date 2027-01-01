using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;

namespace SandboxMmo.Server.Net;

public sealed record InboundClientMessage(ulong EntityId, ushort Op, uint Seq, JsonElement Data);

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
    private readonly ConcurrentQueue<InboundClientMessage> _inboundQueue = new();
    private readonly ConcurrentQueue<ulong> _joinedPlayers = new();
    private readonly ConcurrentQueue<ulong> _leftPlayers = new();
    private readonly IPacketSerializer _serializer;
    private long _nextEntityId = 1000;
    private int _serverSeq;

    public WebSocketGateway(IPacketSerializer serializer)
    {
        _serializer = serializer;
    }

    public int ConnectedSessionCount => _sessions.Count;

    public ulong AllocateEntityId() => (ulong)Interlocked.Increment(ref _nextEntityId);

    public bool TryDequeueJoined(out ulong entityId) => _joinedPlayers.TryDequeue(out entityId);
    public bool TryDequeueLeft(out ulong entityId) => _leftPlayers.TryDequeue(out entityId);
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

    public async Task HandleConnectionAsync(WebSocket socket, CancellationToken ct)
    {
        ulong entityId = AllocateEntityId();
        var session = new ClientSession(entityId, socket);
        _sessions[entityId] = session;
        _joinedPlayers.Enqueue(entityId);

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
            _sessions.TryRemove(entityId, out _);
            _leftPlayers.Enqueue(entityId);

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
