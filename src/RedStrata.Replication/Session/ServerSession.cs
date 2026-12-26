using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Net;
using RedStrata.Replication.Chunks;

namespace RedStrata.Replication.Session;

/// <summary>Server side of one client connection: handshake, chunk streaming, entity sends, acks, intents and player inputs.</summary>
public sealed class ServerSession
{
    /// <summary>
    /// Maximum queued intents per connection. <see cref="ClientSession.SendIntent"/> keeps to it; a client that sends more is
    /// disconnected.
    /// </summary>
    public const int MaxQueuedIntents = SessionMessages.MaxIntentsWaiting;

    private enum State : byte { AwaitingHello, Deciding, Ready, Rejected, Closed }

    private readonly NetServer _net;
    private readonly ConnectionId _connection;
    private readonly ChunkStreamer _streamer;
    private readonly SessionDescriptor _descriptor;
    private readonly ISessionEntityPort? _entities;
    private readonly ISessionAdmitter? _admitter;
    private readonly Queue<byte[]> _intents = new();
    private bool _clientReady;
    private readonly NetChunkSink _chunkSink;
    /// <summary>Fewest ticks a rejected connection stays open so the reject can be delivered before disconnect. At high rates it is a second.</summary>
    private const int RejectGraceTicks = 20;
    private State _state = State.AwaitingHello;
    private int _rejectGraceTicks;
    private HelloMessage _hello;
    private SessionRejectReason _rejectReason;
    private NetReason _endReason;
    private bool _rejectSent;

    /// <summary>Creates a session for one accepted connection.</summary>
    public ServerSession(NetServer net, ConnectionId connection, ChunkStreamer streamer, SessionDescriptor descriptor, ISessionEntityPort? entities = null, ISessionAdmitter? admitter = null)
    {
        _net = net ?? throw new ArgumentNullException(nameof(net));
        _connection = connection;
        _streamer = streamer ?? throw new ArgumentNullException(nameof(streamer));
        _descriptor = descriptor;
        _entities = entities;
        _admitter = admitter;
        _chunkSink = new NetChunkSink(net, connection);
        Inputs = new InputQueue((int)Math.Clamp(descriptor.TickRate, 1u, int.MaxValue));
    }

    /// <summary>Connection this session serves.</summary>
    public ConnectionId Connection => _connection;

    /// <summary>Inputs of the player, one for each tick.</summary>
    public InputQueue Inputs { get; }

    /// <summary>Intents taken from the queue so far. The host sends it with each snapshot, see <see cref="ClientView.IntentsTaken"/>.</summary>
    public ulong IntentsTaken { get; private set; }

    /// <summary>True once the handshake succeeded. Chunks follow when the client has the welcome.</summary>
    public bool IsReady => _state == State.Ready;

    /// <summary>True once the session is rejected or closed and should be dropped by the host.</summary>
    public bool IsFinished => _state is State.Rejected or State.Closed;

    /// <summary>True while the admitter has not decided about the client, see <see cref="Decide"/>.</summary>
    public bool IsDeciding => _state == State.Deciding;

    /// <summary>Asks the admitter again. Call once per server tick; does nothing unless <see cref="IsDeciding"/>.</summary>
    public void Decide()
    {
        if (_state == State.Deciding) Admit();
    }

    /// <summary>
    /// Ends a session that is ready: tells the client why and closes the connection a moment later, or when the client does. What was sent before
    /// arrives first. Nothing more is taken from the client.
    /// </summary>
    public void End(SessionRejectReason reason)
    {
        if (_state != State.Ready) return;
        _intents.Clear();
        Reject(reason, NetReason.Kicked);
    }

    /// <summary>Routes one event from <see cref="NetServer.Poll"/> for this connection. Malformed input is dropped.</summary>
    public void HandleEvent(in NetEvent ev)
    {
        if (ev.Connection != _connection)
        {
            return;
        }

        switch (ev.Type)
        {
            case NetEventType.Disconnected:
                _state = State.Closed;
                break;
            case NetEventType.Message:
                HandleMessage(ev.Channel, ev.Payload.Span);
                break;
        }
    }

    /// <summary>Advances chunk streaming for this client. Call once per server tick.</summary>
    public void Tick(ChunkPos focus)
    {
        if (_state == State.Rejected)
        {
            if (!_rejectSent) SendReject(); // too much was on the way
            if (--_rejectGraceTicks <= 0)
            {
                _state = State.Closed;
                _net.Disconnect(_connection, _endReason);
            }

            return;
        }

        if (_state != State.Ready || !_clientReady)
        {
            return;
        }

        _streamer.Tick(focus, _chunkSink);
    }

    /// <summary>Sends an entity update on the entity channel. Ignored unless ready.</summary>
    public bool SendEntityUpdate(ReadOnlySpan<byte> payload)
    {
        return _state == State.Ready && _net.Send(_connection, SessionMessages.ChannelEntities, payload);
    }

    /// <summary>
    /// Sends a message of the game: u8 type and the body. Once sent it arrives, and in order, unless the connection ends. The client
    /// has the welcome before it. False when nothing was sent: the session is not ready, or too much is on the way; then a later call works.
    /// </summary>
    /// <param name="message">The whole payload; the first byte is <see cref="SessionMessages.TypeMessage"/>.</param>
    public bool SendMessage(ReadOnlySpan<byte> message)
    {
        if (message.Length < 2 || message[0] != SessionMessages.TypeMessage) throw new ArgumentException("Not a message of a game.", nameof(message));
        return _state == State.Ready && _net.Send(_connection, SessionMessages.ChannelControl, message);
    }

    /// <summary>Removes and returns the oldest queued intent payload (including its type byte).</summary>
    public bool TryTakeIntent(out byte[] intent)
    {
        if (_intents.Count == 0)
        {
            intent = Array.Empty<byte>();
            return false;
        }

        intent = _intents.Dequeue();
        IntentsTaken++;
        return true;
    }

    private void HandleMessage(byte channel, ReadOnlySpan<byte> payload)
    {
        if (payload.Length == 0)
        {
            return;
        }

        if (_state == State.AwaitingHello)
        {
            if (channel == SessionMessages.ChannelControl && payload[0] == SessionMessages.TypeHello)
            {
                HandleHello(payload);
            }

            return;
        }

        if (_state != State.Ready)
        {
            return;
        }

        switch (payload[0])
        {
            case SessionMessages.TypeAck when channel == SessionMessages.ChannelControl:
                if (SessionMessages.TryDecodeAck(payload, out ulong snapshotId, out uint earlier))
                {
                    _entities?.OnAck(snapshotId, earlier);
                }

                break;
            case SessionMessages.TypeReady when channel == SessionMessages.ChannelControl:
                _clientReady = true;
                break;
            case SessionMessages.TypeInput when channel == SessionMessages.ChannelInput:
                Inputs.Receive(payload);
                break;
            case SessionMessages.TypeIntent when channel == SessionMessages.ChannelControl:
                if (payload.Length > SessionMessages.MaxIntentBytes || _intents.Count >= MaxQueuedIntents)
                {
                    _state = State.Closed;
                    _net.Disconnect(_connection, NetReason.ProtocolError);
                    break;
                }

                _intents.Enqueue(payload.ToArray());
                break;
        }
    }

    private void HandleHello(ReadOnlySpan<byte> payload)
    {
        if (!SessionMessages.TryDecodeHello(payload, out HelloMessage hello))
        {
            return;
        }

        SessionRejectReason reason = SessionRejectReason.None;
        if (hello.ProtocolVersion != SessionMessages.WireVersion(_descriptor.ProtocolVersion))
        {
            reason = SessionRejectReason.VersionMismatch;
        }
        else if (hello.ContentHash != _descriptor.ContentHash)
        {
            reason = SessionRejectReason.ContentMismatch;
        }
        else if (hello.SchemaHash != _descriptor.SchemaHash)
        {
            reason = SessionRejectReason.SchemaMismatch;
        }

        if (reason != SessionRejectReason.None)
        {
            Reject(reason, NetReason.Rejected);
            return;
        }

        _hello = hello;
        Admit();
    }

    private void Admit()
    {
        uint netId = 0;
        ulong serverTick = 0;
        if (_admitter is not null)
        {
            switch (_admitter.Admit(_connection, in _hello, out SessionRejectReason reason, out netId, out serverTick))
            {
                case SessionAdmission.Waiting:
                    _state = State.Deciding;
                    return;
                case SessionAdmission.Admitted:
                    break;
                default:
                    _hello = default;
                    Reject(reason, NetReason.Rejected);
                    return;
            }
        }

        _hello = default;
        _state = State.Ready;
        var welcome = new WelcomeMessage(_descriptor.TickRate, _descriptor.Seed, serverTick, netId);
        _net.Send(_connection, SessionMessages.ChannelControl, SessionMessages.EncodeWelcome(welcome));
    }

    private void Reject(SessionRejectReason reason, NetReason end)
    {
        _state = State.Rejected;
        _rejectReason = reason;
        _endReason = end;
        _rejectGraceTicks = (int)Math.Clamp(_descriptor.TickRate, RejectGraceTicks, 1000u);
        SendReject();
    }

    private void SendReject() =>
        _rejectSent = _net.Send(_connection, SessionMessages.ChannelControl, SessionMessages.EncodeReject(_rejectReason));

    private sealed class NetChunkSink(NetServer net, ConnectionId connection) : IChunkSink
    {
        public bool TrySend(ReadOnlySpan<byte> payload)
        {
            return net.Send(connection, SessionMessages.ChannelChunks, payload);
        }
    }
}
