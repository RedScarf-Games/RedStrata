using System;
using System.Collections.Generic;

namespace RedStrata.Net.Discovery;

/// <summary>Source of discovered game servers. Driven by periodic <see cref="Update"/> calls.</summary>
public interface IDiscoveryProvider
{
    /// <summary>Begins discovery. Implementations may query immediately.</summary>
    void Start();

    /// <summary>Stops discovery and clears the server list.</summary>
    void Stop();

    /// <summary>Advances discovery to <paramref name="nowMs"/>: sends queries, collects responses and expires stale servers.</summary>
    void Update(long nowMs);

    /// <summary>Currently known servers, sorted deterministically (name, then address).</summary>
    IReadOnlyList<DiscoveredServer> Servers { get; }

    /// <summary>Raised when the server list membership or any server's content changes.</summary>
    event Action? ServersChanged;
}
