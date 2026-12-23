namespace RedStrata.Net.Discovery;

/// <summary>Tuning for <see cref="LanDiscovery"/>.</summary>
public sealed class LanDiscoveryOptions
{
    /// <summary>Interval between broadcast queries, in milliseconds.</summary>
    public long QueryIntervalMs { get; set; } = 2000;

    /// <summary>A server not seen for this long is removed, in milliseconds.</summary>
    public long ExpiryMs { get; set; } = 10000;

    /// <summary>Seed for nonce generation.</summary>
    public ulong Seed { get; set; } = 1;

    /// <summary>Upper bound on tracked servers. Extra responders are ignored.</summary>
    public int MaxServers { get; set; } = 64;

    /// <summary>Extra query targets sent alongside the broadcast address on every query (e.g. <see cref="DiscoveryTargets"/>).</summary>
    public System.Collections.Generic.List<NetAddress> ExtraTargets { get; } = new();
}
