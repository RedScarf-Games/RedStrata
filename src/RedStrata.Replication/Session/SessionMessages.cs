using System;
using System.Buffers.Binary;
using System.Text;
using RedStrata.Core.Determinism;
using RedStrata.Core.Serialization;
using RedStrata.Net;
using RedStrata.World;

namespace RedStrata.Replication.Session;

/// <summary>Identity and world parameters the server advertises in GameWelcome and checks in GameHello.</summary>
public readonly record struct SessionDescriptor(uint ProtocolVersion, ulong ContentHash, ulong SchemaHash, uint TickRate, ulong Seed);

/// <summary>Decoded GameHello body sent by a client.</summary>
public readonly record struct HelloMessage(uint ProtocolVersion, ulong ContentHash, ulong SchemaHash, string Name)
{
    /// <summary>What the game sends to prove who the player is, at most <see cref="SessionMessages.MaxLoginBytes"/>. The engine does not read it.</summary>
    public ReadOnlyMemory<byte> Login { get; init; }
}

/// <summary>Decoded GameWelcome body sent by the server.</summary>
public readonly record struct WelcomeMessage(uint TickRate, ulong Seed, ulong ServerTick, uint NetId);

/// <summary>Reason a server refuses a client during the session handshake, or removes it later.</summary>
public enum SessionRejectReason : byte
{
    /// <summary>No reason given.</summary>
    None = 0,
    /// <summary>Protocol version differs.</summary>
    VersionMismatch = 1,
    /// <summary>Content hash differs.</summary>
    ContentMismatch = 2,
    /// <summary>Component schema hash differs.</summary>
    SchemaMismatch = 3,
    /// <summary>Server is full.</summary>
    ServerFull = 4,
    /// <summary>Player is banned on this server.</summary>
    Banned = 5,
    /// <summary>Player name rejected by the server.</summary>
    NameRejected = 6,
    /// <summary>The server cannot read the saved state of the player right now. Joining again later can succeed.</summary>
    RecordUnavailable = 7,
    /// <summary>A newer version of the server saved the state of the player. This one leaves it alone.</summary>
    RecordTooNew = 8,
    /// <summary>The game refuses the player and says no more.</summary>
    LoginRefused = 9,
    /// <summary>The server removed the player from the game.</summary>
    Kicked = 10,
    /// <summary>The same player joined over another connection, which takes the place of this one.</summary>
    Replaced = 11,
    /// <summary>The game did not decide in time whether the player may join. Joining again later can succeed.</summary>
    LoginTimeout = 12,
    /// <summary>
    /// First value for reasons of a game: this one and all above it, up to 255. The engine carries them to the client and gives them no meaning.
    /// </summary>
    FirstOfGame = 128,
}

/// <summary>Wire type identifiers and codecs for session control messages.</summary>
/// <remarks>Every payload starts with a one-byte type. Decoders validate the type and bounds and return false on malformed input.</remarks>
public static class SessionMessages
{
    /// <summary>
    /// Number of the engine's own wire format. It rises when an older peer would misread a message. Version 4 has chunks with
    /// partly filled cells, player inputs, the ready message, chunk messages that carry their order, snapshots that count the
    /// intents taken, flag a complete own state and have no base snapshot (what they do not name stays), and acknowledgements with a 32-bit mask of the
    /// snapshots before the named one. Version 5 adds the login of a hello and the messages of a game from the server.
    /// </summary>
    public const uint EngineWireVersion = 5;

    /// <summary>GameHello, client to server.</summary>
    public const byte TypeHello = 0x01;
    /// <summary>GameWelcome, server to client.</summary>
    public const byte TypeWelcome = 0x02;
    /// <summary>GameReject, server to client: instead of a welcome, or later to end the session.</summary>
    public const byte TypeReject = 0x03;
    /// <summary>Ack, client to server, carries the last applied server snapshot id.</summary>
    public const byte TypeAck = 0x04;
    /// <summary>
    /// Ready, client to server, after the welcome. Only then the server streams chunks: they use another channel and could arrive
    /// before the welcome, which holds the seed that the client needs for its world.
    /// </summary>
    public const byte TypeReady = 0x05;
    /// <summary>Intent, client to server; the remainder of the payload is opaque to the session layer.</summary>
    public const byte TypeIntent = 0x30;
    /// <summary>
    /// Player inputs, client to server: u64 number of the newest one, u8 count, then for each number up to that one, oldest first,
    /// u8 length and the bytes. See <see cref="InputQueue"/>.
    /// </summary>
    public const byte TypeInput = 0x31;

    /// <summary>Message of the game, server to client, on the control channel: u8 type and the body.</summary>
    public const byte TypeMessage = 0x32;

    /// <summary>Control channel (ReliableOrdered).</summary>
    public const byte ChannelControl = 0;
    /// <summary>Entity channel (UnreliableSequenced), server to client.</summary>
    public const byte ChannelEntities = 2;
    /// <summary>Input channel, client to server: the same as <see cref="ChannelEntities"/>, whose other direction is free.</summary>
    public const byte ChannelInput = ChannelEntities;
    /// <summary>Chunk channel (ReliableUnordered).</summary>
    public const byte ChannelChunks = 3;

    /// <summary>Maximum UTF-8 bytes of a player name in a hello. A server may allow less.</summary>
    public const int MaxNameBytes = 128;
    /// <summary>Maximum size of <see cref="HelloMessage.Login"/>.</summary>
    public const int MaxLoginBytes = 4096;
    /// <summary>Maximum total size of an intent payload including its type byte.</summary>
    public const int MaxIntentBytes = 4096;
    /// <summary>
    /// Maximum number of intents of one client on the way to the server or waiting there. The client sends no more until a snapshot
    /// confirms some, so nothing is dropped.
    /// </summary>
    public const int MaxIntentsWaiting = 256;
    /// <summary>Maximum size of one player input. The smallest is 1 byte.</summary>
    public const int MaxInputBytes = 64;
    /// <summary>Maximum number of inputs in one packet: the newest and those that a lost packet before it held.</summary>
    public const int MaxInputsPerPacket = 8;
    /// <summary>Largest distance, up or down, that a snapshot tells of the inputs that wait on the server.</summary>
    public const int MaxInputsWaiting = 64;

    /// <summary>Checks the settings that both sides of a session share: a game may add channels after the four of the engine.</summary>
    /// <exception cref="ArgumentException">They are out of range, or a channel of the engine has another kind.</exception>
    public static void Validate(NetConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();
        ChannelKind[] channels = config.Channels;
        if (channels.Length <= ChannelChunks || channels[ChannelControl] != ChannelKind.ReliableOrdered
            || channels[ChannelEntities] != ChannelKind.UnreliableSequenced || channels[ChannelChunks] != ChannelKind.ReliableUnordered)
            throw new ArgumentException("The first four channels belong to the engine. Leave them as they are by default.", nameof(config));
    }

    /// <summary>
    /// The content hash of a session: the number of the game, its materials and the height range of the world. Server and client
    /// both make it with this method, so they cannot differ in one of the three and still play.
    /// </summary>
    /// <param name="game">Hash of what only the game knows, 0 for none.</param>
    /// <param name="materials">Materials and block states of the game.</param>
    /// <param name="layout">Height range of the world.</param>
    public static ulong ContentHash(ulong game, MaterialRegistry materials, WorldLayout layout)
    {
        ArgumentNullException.ThrowIfNull(materials);
        return Hash64.Mix2(Hash64.Mix(game, (long)materials.ContentHash()), layout.MinY, layout.MaxY);
    }

    /// <summary>
    /// What the first field of hello holds on the wire for the protocol version of a game: both that and
    /// <see cref="EngineWireVersion"/> must be the same on the two sides. The highest bit is set, so it differs from the plain
    /// version that peers sent before there was an engine number.
    /// </summary>
    internal static uint WireVersion(uint protocolVersion) =>
        (uint)Hash64.Mix(EngineWireVersion, protocolVersion) | 0x8000_0000;

    /// <summary>Encodes a GameHello. Throws ArgumentException if the name exceeds <see cref="MaxNameBytes"/> or the login <see cref="MaxLoginBytes"/>.</summary>
    public static byte[] EncodeHello(in HelloMessage hello)
    {
        if (Encoding.UTF8.GetByteCount(hello.Name) > MaxNameBytes)
        {
            throw new ArgumentException("Player name exceeds the session limit.", nameof(hello));
        }

        if (hello.Login.Length > MaxLoginBytes) throw new ArgumentException("The login exceeds " + MaxLoginBytes + " bytes.", nameof(hello));
        var w = new ByteWriter(64);
        w.WriteU8(TypeHello);
        w.WriteVarU32(hello.ProtocolVersion);
        w.WriteU64(hello.ContentHash);
        w.WriteU64(hello.SchemaHash);
        w.WriteString(hello.Name);
        w.WriteBlob(hello.Login.Span);
        return w.ToArray();
    }

    /// <summary>Encodes a GameWelcome.</summary>
    public static byte[] EncodeWelcome(in WelcomeMessage welcome)
    {
        var w = new ByteWriter(40);
        w.WriteU8(TypeWelcome);
        w.WriteVarU32(welcome.TickRate);
        w.WriteU64(welcome.Seed);
        w.WriteU64(welcome.ServerTick);
        w.WriteVarU32(welcome.NetId);
        return w.ToArray();
    }

    /// <summary>Encodes a GameReject.</summary>
    public static byte[] EncodeReject(SessionRejectReason reason)
    {
        return [TypeReject, (byte)reason];
    }

    /// <summary>Encodes an Ack: the last applied server snapshot id and a mask of the 32 before it.</summary>
    public static byte[] EncodeAck(ulong snapshotId, uint earlier = 0)
    {
        var message = new byte[AckBytes];
        WriteAck(message, snapshotId, earlier);
        return message;
    }

    /// <summary>Length of an acknowledgement.</summary>
    internal const int AckBytes = 13;

    /// <summary>Writes an acknowledgement into <paramref name="message"/>, <see cref="AckBytes"/> long, without allocating.</summary>
    internal static void WriteAck(Span<byte> message, ulong snapshotId, uint earlier)
    {
        message[0] = TypeAck;
        BinaryPrimitives.WriteUInt64LittleEndian(message[1..], snapshotId);
        BinaryPrimitives.WriteUInt32LittleEndian(message[9..], earlier);
    }

    /// <summary>Decodes a GameHello. Returns false for a wrong type, truncated data, or trailing bytes.</summary>
    public static bool TryDecodeHello(ReadOnlySpan<byte> payload, out HelloMessage hello)
    {
        hello = default;
        if (payload.Length < 1 || payload[0] != TypeHello)
        {
            return false;
        }

        try
        {
            var r = new ByteReader(payload.Slice(1));
            uint version = r.ReadVarU32();
            ulong content = r.ReadU64();
            ulong schema = r.ReadU64();
            string name = r.ReadString(MaxNameBytes);

            // An engine before version 5 sends no login. It must still get the answer that its version differs.
            byte[] login = r.Remaining == 0 ? [] : r.ReadBlob(MaxLoginBytes).ToArray();
            r.ExpectEnd();
            hello = new HelloMessage(version, content, schema, name) { Login = login };
            return true;
        }
        catch (WireFormatException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Decodes a GameWelcome. Returns false on malformed input.</summary>
    public static bool TryDecodeWelcome(ReadOnlySpan<byte> payload, out WelcomeMessage welcome)
    {
        welcome = default;
        if (payload.Length < 1 || payload[0] != TypeWelcome)
        {
            return false;
        }

        try
        {
            var r = new ByteReader(payload.Slice(1));
            uint rate = r.ReadVarU32();
            ulong seed = r.ReadU64();
            ulong tick = r.ReadU64();
            uint netId = r.ReadVarU32();
            r.ExpectEnd();
            welcome = new WelcomeMessage(rate, seed, tick, netId);
            return true;
        }
        catch (WireFormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// Decodes a GameReject. Returns false on malformed input. A reason that this version does not know, from a newer server,
    /// reads as <see cref="SessionRejectReason.None"/>: the client is refused all the same.
    /// </summary>
    public static bool TryDecodeReject(ReadOnlySpan<byte> payload, out SessionRejectReason reason)
    {
        reason = SessionRejectReason.None;
        if (payload.Length != 2 || payload[0] != TypeReject)
        {
            return false;
        }

        if (payload[1] is <= (byte)SessionRejectReason.LoginTimeout or >= (byte)SessionRejectReason.FirstOfGame) reason = (SessionRejectReason)payload[1];
        return true;
    }

    /// <summary>Decodes an Ack. Returns false on malformed input.</summary>
    public static bool TryDecodeAck(ReadOnlySpan<byte> payload, out ulong snapshotId, out uint earlier)
    {
        snapshotId = 0;
        earlier = 0;
        if (payload.Length != 13 || payload[0] != TypeAck)
        {
            return false;
        }

        snapshotId = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(payload.Slice(1));
        earlier = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(9));
        return true;
    }
}
