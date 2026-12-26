using System;
using System.Collections.Generic;
using RedStrata.Hosting;
using RedStrata.Net;
using RedStrata.Net.Security;

namespace RedStrata.Server;

/// <summary>Configuration for a hosted game server. Plain data; the server does not mutate it.</summary>
public sealed class GameServerOptions
{
    /// <summary>Optional hook invoked once at the end of every GameServer.Step (for example to pump a host-thread queue).</summary>
    public Action<GameServer>? AfterStep { get; init; }

    /// <summary>Display name advertised over LAN discovery and in logs.</summary>
    public string Name { get; init; } = "RedStrata Server";

    /// <summary>Maximum simultaneously admitted players.</summary>
    public int MaxPlayers { get; init; } = 16;

    /// <summary>Value of <see cref="MaxNameBytes"/> when it is not set.</summary>
    public const int DefaultMaxNameBytes = 32;

    /// <summary>Longest player name in UTF-8 bytes, 1 to 128.</summary>
    public int MaxNameBytes { get; init; } = DefaultMaxNameBytes;

    /// <summary>Intents taken from each player per tick, 1 to 256. The others wait for the next tick.</summary>
    public int IntentsPerTick { get; init; } = 16;

    /// <summary>
    /// Seconds that a game has for an answer which it gives later, <see cref="JoinDecision.Wait"/>: 1 to 14, because a client gives up after 15.
    /// </summary>
    public int LoginSeconds { get; init; } = 10;

    private readonly int? _tickRate;

    /// <summary>
    /// Simulation ticks per second. Not set: the rate of <see cref="HostedWorldOptions.Simulation"/> in
    /// <see cref="HostedWorld"/>, which is 20 unless the game changes it. The server refuses to start when this is set to
    /// another rate than that of the world.
    /// </summary>
    public int TickRate { get => _tickRate ?? HostedWorld.Simulation.TickRate; init => _tickRate = value; }

    /// <summary>
    /// Chunks that a client can show around its player, 0 to 32: the same number as <c>RemoteWorldOptions.ViewRadius</c> there. The
    /// server sends <see cref="ViewMarginChunks"/> more, because a chunk is drawn only when those around it are there.
    /// </summary>
    public int ViewRadiusChunks { get; init; } = 8;

    /// <summary>Chunks that are streamed beyond <see cref="ViewRadiusChunks"/>.</summary>
    public const int ViewMarginChunks = 1;

    /// <summary>Chunks beyond those that are streamed kept resident before unloading (streamer hysteresis).</summary>
    public const int UnloadHysteresisChunks = 2;

    /// <summary>Entities that a client gets at most, the nearest to its player, 1 to 256.</summary>
    public int NearestK { get; init; } = 32;

    /// <summary>Metres around its player in which a client gets entities. Above 0.</summary>
    public double InterestRadius { get; init; } = 128;

    /// <summary>
    /// Per-session, per-tick entity replication budget in bytes. The server limits it to 256 and to what fits one datagram, about
    /// 1100 bytes; the entities that are left out follow in the next ticks, the longest waiting first.
    /// </summary>
    public int EntityBudgetBytes { get; init; } = 64 * 1024;

    /// <summary>
    /// Transport settings. The protocol, the channels and the sizes must be those of the clients, so give both the same object, see
    /// <c>RemoteWorldOptions.NetConfig</c>.
    /// </summary>
    public required NetConfig NetConfig { get; init; }

    /// <summary>Full hosted world configuration. Codecs is replaced by the server during construction.</summary>
    public required HostedWorldOptions HostedWorld { get; init; }

    /// <summary>Server long-term identity key used by the handshake.</summary>
    public required ISigningKey IdentityKey { get; init; }

    /// <summary>Crypto provider used by the handshake and fingerprinting.</summary>
    public required ICryptoProvider Crypto { get; init; }

    /// <summary>Hex fingerprint of the identity key, advertised for pinning.</summary>
    public string Fingerprint { get; init; } = string.Empty;

    /// <summary>Whether LAN discovery responses are enabled.</summary>
    public bool LanDiscovery { get; init; } = true;

    /// <summary>Unused, reserved. LAN discovery responds on the game socket (see <see cref="GamePort"/>).</summary>
    public ushort LanDiscoveryPort { get; init; } = 27501;

    /// <summary>UDP port of the game server.</summary>
    public ushort GamePort { get; init; } = 27500;

    /// <summary>Seconds between automatic saves; zero or less disables autosave.</summary>
    public int AutosaveSeconds { get; init; } = 300;

    /// <summary>Player names refused on admission (case-insensitive).</summary>
    public IReadOnlyList<string> BanList { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Hash of the other content that a client must have the same, such as recipes or terrain numbers. The server compares the
    /// materials, the codecs and the height range of the world by itself.
    /// </summary>
    public ulong ContentHash { get; init; }
}
