using System;
using RedStrata.Core.Mathematics;
using RedStrata.Net;
using RedStrata.Replication.Chunks;
using RedStrata.World.Voxels;

namespace RedStrata.Replication.Session;

/// <summary>Takes a message of the game that the server sent. <paramref name="body"/> is valid during the call.</summary>
public delegate void SessionMessageHandler(byte type, ReadOnlySpan<byte> body);

/// <summary>Client side of the session: handshake, chunk application, entity forwarding, acks, intents and player inputs.</summary>
public sealed class ClientSession
{
    /// <summary>Maximum intent payload size accepted by <see cref="SendIntent"/>.</summary>
    public const int MaxIntentBytes = SessionMessages.MaxIntentBytes;

    private readonly NetClient _net;
    private readonly InputWriter _inputs = new();
    private readonly Func<WelcomeMessage, ChunkReceiver>? _createReceiver;
    private ChunkReceiver? _receiver;
    private readonly HelloMessage _hello;
    private readonly ISessionEntityPort? _entities;
    private bool _helloSent;
    private ulong _intentsTaken;

    /// <summary>Creates a client session. The hello is sent automatically when the transport connects.</summary>
    public ClientSession(NetClient net, VoxelWorld world, int acceptRadius, HelloMessage hello, ISessionEntityPort? entities = null)
    {
        _net = net ?? throw new ArgumentNullException(nameof(net));
        ArgumentNullException.ThrowIfNull(world);
        _receiver = new ChunkReceiver(world, acceptRadius);
        _hello = hello;
        _entities = entities;
    }

    /// <summary>
    /// Creates a client session whose world depends on the welcome, for example on its seed. <paramref name="receiver"/> is called
    /// once, before any chunk arrives; an exception from it comes out of <see cref="Update"/>.
    /// </summary>
    public ClientSession(NetClient net, Func<WelcomeMessage, ChunkReceiver> receiver, HelloMessage hello, ISessionEntityPort? entities = null)
    {
        _net = net ?? throw new ArgumentNullException(nameof(net));
        _createReceiver = receiver ?? throw new ArgumentNullException(nameof(receiver));
        _hello = hello;
        _entities = entities;
    }

    /// <summary>True after the server welcomed this client.</summary>
    public bool IsReady { get; private set; }

    /// <summary>What was wrong with a welcome or a rejection that could not be read; null while all were good. The session never gets ready then.</summary>
    public string? Fault { get; private set; }

    /// <summary>
    /// Makes <see cref="HelloMessage.Login"/> when the transport is connected, from the <see cref="NetClient.Binding"/> of the connection.
    /// An exception comes out of <see cref="Update"/>. Null: the login of the hello is sent as it is.
    /// </summary>
    public Func<ReadOnlyMemory<byte>, ReadOnlyMemory<byte>>? Login { get; init; }

    /// <summary>
    /// Gets the messages of the game, type and body, from <see cref="Update"/> and in the order of the server. The span is valid during the
    /// call. It must not dispose what the session uses.
    /// </summary>
    public SessionMessageHandler? MessageReceived { get; init; }

    /// <summary>Set when the server rejects the handshake, or ends the session later and says why.</summary>
    public SessionRejectReason? RejectReason { get; private set; }

    /// <summary>Server parameters received in GameWelcome, valid once <see cref="IsReady"/> is true.</summary>
    public WelcomeMessage Welcome { get; private set; }

    /// <summary>Number of chunks currently tracked by the receiver.</summary>
    public int LoadedChunks => _receiver?.LoadedCount ?? 0;

    /// <summary>Updates the chunk receiver's focus for the acceptance radius.</summary>
    public void SetFocus(ChunkPos focus) => _receiver?.SetFocus(focus);

    /// <summary>Drains transport events and dispatches them. Call once per frame or tick.</summary>
    public void Update()
    {
        _net.Update();
        while (_net.Poll(out NetEvent ev))
        {
            Dispatch(in ev);
        }

        // Coalesce: at most one ack per Update, carrying the newest applied snapshot id.
        if (IsReady && _entities is not null && _entities.TryGetAck(out ulong snapshotId, out uint earlier))
        {
            SendAck(snapshotId, earlier);
        }
    }

    /// <summary>
    /// Number of the last input that was sent or skipped, from 1; 0 before the first. A snapshot tells which one the server used
    /// last, see <see cref="EntityMirror.LastInput"/>.
    /// </summary>
    public ulong LastInputSent => _inputs.Last;

    /// <summary>
    /// Sends the input for one step of the player, 1 to <see cref="SessionMessages.MaxInputBytes"/> bytes, and returns its number;
    /// 0 when the session is not ready. Call it once per server tick. The packet may get lost: the next ones repeat it.
    /// </summary>
    public ulong SendInput(ReadOnlySpan<byte> input)
    {
        if (input.Length is < 1 or > SessionMessages.MaxInputBytes)
            throw new ArgumentException("An input has 1 to " + SessionMessages.MaxInputBytes + " bytes.", nameof(input));
        if (!IsReady) return 0;
        _net.Send(SessionMessages.ChannelInput, _inputs.Next(input));
        return _inputs.Last;
    }

    /// <summary>
    /// Leaves out the numbers of steps that were not made, for example while the game was paused. The server used up some numbers
    /// in that time, and an input with such a number would come too late.
    /// </summary>
    public void SkipInputs(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (count > 0) _inputs.Skip(count);
    }

    /// <summary>Intents sent so far.</summary>
    public ulong IntentsSent { get; private set; }

    /// <summary>
    /// Sends an intent to the server. Once sent, it arrives, and in order, unless the connection ends. False when nothing was sent:
    /// the session is not ready, the payload is too large, or too many are on the way or wait at the server: at most
    /// <see cref="SessionMessages.MaxIntentsWaiting"/>, fewer large ones. In the last case a later call works.
    /// </summary>
    public bool SendIntent(ReadOnlySpan<byte> body)
    {
        if (!IsReady || body.Length + 1 > MaxIntentBytes || IntentsSent - _intentsTaken >= SessionMessages.MaxIntentsWaiting)
        {
            return false;
        }

        byte[] buffer = new byte[body.Length + 1];
        buffer[0] = SessionMessages.TypeIntent;
        body.CopyTo(buffer.AsSpan(1));
        if (!_net.Send(SessionMessages.ChannelControl, buffer)) return false;
        IntentsSent++;
        return true;
    }

    /// <summary>
    /// Makes room for new intents. Call it with <see cref="EntityMirror.IntentsTaken"/> after each applied snapshot. False when the
    /// server confirms more than were sent.
    /// </summary>
    public bool ConfirmIntents(ulong taken)
    {
        if (taken > IntentsSent) return false;
        _intentsTaken = Math.Max(_intentsTaken, taken);
        return true;
    }

    /// <summary>
    /// Acknowledges applied entity snapshots on the control channel, see <see cref="ISessionEntityPort.OnAck"/>.
    /// </summary>
    public bool SendAck(ulong snapshotId, uint earlier = 0)
    {
        if (!IsReady) return false;
        Span<byte> message = stackalloc byte[SessionMessages.AckBytes];
        SessionMessages.WriteAck(message, snapshotId, earlier);
        return _net.Send(SessionMessages.ChannelControl, message);
    }

    private void Dispatch(in NetEvent ev)
    {
        switch (ev.Type)
        {
            case NetEventType.Connected:
                if (!_helloSent)
                {
                    _helloSent = true;
                    HelloMessage hello = _hello with { ProtocolVersion = SessionMessages.WireVersion(_hello.ProtocolVersion) };
                    if (Login is not null) hello = hello with { Login = Login(_net.Binding) };
                    _net.Send(SessionMessages.ChannelControl, SessionMessages.EncodeHello(in hello));
                }

                break;
            case NetEventType.Disconnected:
                IsReady = false;
                break;
            case NetEventType.Message:
                HandleMessage(ev.Channel, ev.Payload.Span);
                break;
        }
    }

    private void HandleMessage(byte channel, ReadOnlySpan<byte> payload)
    {
        if (payload.Length == 0)
        {
            return;
        }

        switch (channel)
        {
            case SessionMessages.ChannelControl:
                HandleControl(payload);
                break;
            case SessionMessages.ChannelChunks:
                if (IsReady)
                {
                    _receiver!.Apply(payload);
                }

                break;
            case SessionMessages.ChannelEntities:
                if (IsReady)
                {
                    _entities?.OnEntityPayload(payload);
                }

                break;
        }
    }

    private void HandleControl(ReadOnlySpan<byte> payload)
    {
        if (payload[0] == SessionMessages.TypeWelcome && !IsReady && RejectReason is null)
        {
            if (SessionMessages.TryDecodeWelcome(payload, out WelcomeMessage welcome))
            {
                if (_createReceiver is not null) _receiver = _createReceiver(welcome);
                Welcome = welcome;
                IsReady = true;
                _net.Send(SessionMessages.ChannelControl, [SessionMessages.TypeReady]);
            }
            else
            {
                Fault ??= "malformed welcome";
            }
        }
        else if (payload[0] == SessionMessages.TypeReject && RejectReason is null)
        {
            if (SessionMessages.TryDecodeReject(payload, out SessionRejectReason reason))
            {
                RejectReason = reason;
                IsReady = false;
            }
            else
            {
                Fault ??= "malformed rejection";
            }
        }
        else if (payload[0] == SessionMessages.TypeMessage && IsReady)
        {
            if (payload.Length < 2) Fault ??= "a message without a type";
            else MessageReceived?.Invoke(payload[1], payload[2..]);
        }
    }
}
