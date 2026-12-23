using System;

namespace RedStrata.Net.Discovery;

/// <summary>A game server found by discovery. Fields are updated by <see cref="LanDiscovery"/>.</summary>
public sealed class DiscoveredServer
{
    internal DiscoveredServer(NetAddress address)
    {
        Address = address;
        Name = string.Empty;
        AppInfo = Array.Empty<byte>();
        RttMs = -1;
    }

    /// <summary>Game address: source IP (or simulated host) with the advertised game port.</summary>
    public NetAddress Address { get; internal set; }
    /// <summary>Display name.</summary>
    public string Name { get; internal set; }
    /// <summary>Current player count.</summary>
    public ushort PlayerCount { get; internal set; }
    /// <summary>Maximum player count.</summary>
    public ushort MaxPlayers { get; internal set; }
    /// <summary>Opaque application blob.</summary>
    public byte[] AppInfo { get; internal set; }
    /// <summary>Identity fingerprint, or null when the server did not send one.</summary>
    public byte[]? Fingerprint { get; internal set; }
    /// <summary>Protocol version advertised by the server.</summary>
    public uint ProtocolVersion { get; internal set; }
    /// <summary>Clock time of the most recent matching response.</summary>
    public long LastSeenMs { get; internal set; }
    /// <summary>Round trip time from the nonce match, or -1 when unknown.</summary>
    public long RttMs { get; internal set; }
}
