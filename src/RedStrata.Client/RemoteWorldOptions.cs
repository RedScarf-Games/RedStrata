using System;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Lighting;
using RedStrata.Net;
using RedStrata.Net.Security;
using RedStrata.Replication.Session;
using RedStrata.World;

namespace RedStrata.Client;

/// <summary>Where an entity is and where it looks. The yaw is in radians.</summary>
public readonly record struct Pose(Double3 Position, double Yaw);

/// <summary>State of a <see cref="RemoteWorld"/>.</summary>
public enum RemoteState
{
    /// <summary>The server has not answered yet. There is no world.</summary>
    Connecting,

    /// <summary>The world is there; the chunks around the player are on their way.</summary>
    Loading,

    /// <summary>The player can move.</summary>
    Playing,

    /// <summary>The connection ended, see <see cref="RemoteWorld.CloseReason"/>. The world stays readable until it is disposed.</summary>
    Closed,
}

/// <summary>What a <see cref="RemoteWorld"/> needs. Materials, codecs, layout and field must be those of the server.</summary>
/// <param name="Server">Address of the server.</param>
/// <param name="PlayerName">Name to join with, at most 128 bytes in UTF-8. The server may allow less, by default 32.</param>
/// <param name="Trust">Decides whether the key of the server is accepted.</param>
/// <param name="Layout">Height range of the world.</param>
/// <param name="Materials">Materials of the game.</param>
/// <param name="Field">Makes the natural terrain from the seed that the server sends.</param>
/// <param name="Codecs">Component codecs of the game, frozen.</param>
public sealed record RemoteWorldOptions(NetAddress Server, string PlayerName, ITrustStore Trust, WorldLayout Layout,
    MaterialRegistry Materials, Func<ulong, IBaseField> Field, ComponentCodecRegistry Codecs)
{
    /// <summary>
    /// Transport settings. Make one object where the client and the server both see it, and give it to both: the protocol, the
    /// channels and the sizes must be the same.
    /// </summary>
    public NetConfig NetConfig { get; init; } = new();

    /// <summary>
    /// Hash of the other content that both sides must have the same, such as recipes or terrain numbers. The server compares
    /// <see cref="Materials"/>, <see cref="Codecs"/> and <see cref="Layout"/> by itself and refuses a client that differs.
    /// </summary>
    public ulong ContentHash { get; init; }

    /// <summary>
    /// Makes what the player proves to the server with, at most 4096 bytes: a token, a password or a signature. The game's
    /// <c>GameServerContext.AdmitPlayer</c> reads it. It gets 32 bytes that only this client and this server know and that are new for each
    /// connection. Sign them, and what a false server receives is of no use at the real one. It is called once, from
    /// <see cref="RemoteWorld.Update"/>, when the server has proved its key. Null: nothing is sent.
    /// </summary>
    public Func<ReadOnlyMemory<byte>, ReadOnlyMemory<byte>>? Login { get; init; }

    /// <summary>
    /// Chunks around the focus with terrain and light, 2 to 32. A server with the same number in
    /// <c>GameServerOptions.ViewRadiusChunks</c> sends enough for a complete view; it decides which chunks it sends.
    /// </summary>
    public int ViewRadius { get; init; } = 8;

    /// <summary>Worker threads for terrain and the view; 0 for a number that fits the machine.</summary>
    public int WorkerThreads { get; init; }

    /// <summary>Turns light on. Null: no light.</summary>
    public LightPropsResolver? Light { get; init; }

    /// <summary>
    /// Reads the pose of an entity from its components, null for an entity without one. Needed for
    /// <see cref="RemoteWorld.TryGetPose"/>, and to find out when the chunks around the player are there.
    /// </summary>
    public required Func<EntityWorld, Entity, Pose?> PoseOf { get; init; }

    /// <summary>
    /// How far behind the newest snapshot other entities are shown, 0 to 0.5 seconds. It covers late and lost packets; at a low tick
    /// rate it is at least three ticks.
    /// </summary>
    public double InterpolationSeconds { get; init; } = 0.1;

    /// <summary>Entities the client takes at most. A server that sends more is left.</summary>
    public int MaxEntities { get; init; } = 4096;

    /// <summary>
    /// Chunks the client takes at most. A server that sends more is left. The default is twice the largest square that a
    /// <c>GameServer</c> streams, because after a teleport the new land arrives before the old one is dropped.
    /// </summary>
    public int MaxChunks { get; init; } = 10_500;

    /// <summary>Socket to use instead of a new UDP socket, for tests. It is not disposed.</summary>
    public IDatagramSocket? Socket { get; init; }

    /// <summary>Clock to use instead of the system timer, for tests.</summary>
    public IClock? Clock { get; init; }

    /// <summary>Gets problems of the connection.</summary>
    public Logger? Logger { get; init; }

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrEmpty(PlayerName);
        ArgumentNullException.ThrowIfNull(Trust);
        ArgumentNullException.ThrowIfNull(Materials);
        ArgumentNullException.ThrowIfNull(Field);
        ArgumentNullException.ThrowIfNull(Codecs);
        SessionMessages.Validate(NetConfig);
        ArgumentNullException.ThrowIfNull(PoseOf);
        ArgumentOutOfRangeException.ThrowIfLessThan(ViewRadius, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ViewRadius, 32);
        ArgumentOutOfRangeException.ThrowIfNegative(WorkerThreads);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxEntities, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxChunks, 9);
        if (!(InterpolationSeconds is >= 0 and <= 0.5))
            throw new ArgumentOutOfRangeException(nameof(InterpolationSeconds), InterpolationSeconds, "Must be 0 to 0.5 seconds.");
    }
}
