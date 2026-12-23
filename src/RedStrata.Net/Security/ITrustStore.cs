using System;
using RedStrata.Net;

namespace RedStrata.Net.Security;

/// <summary>Decides whether a server's static identity key is acceptable for a given address.</summary>
public interface ITrustStore
{
    /// <summary>Returns true when <paramref name="serverKey64"/> (X||Y, P-256) is trusted for <paramref name="server"/>.</summary>
    bool IsTrusted(in NetAddress server, ReadOnlySpan<byte> serverKey64);
}

/// <summary>
/// Accepts any server key. Insecure: vulnerable to man-in-the-middle. Only for loopback, tests and tooling.
/// </summary>
public sealed class AcceptAnyTrustStore : ITrustStore
{
    /// <summary>Shared instance.</summary>
    public static readonly AcceptAnyTrustStore Instance = new();

    /// <inheritdoc/>
    public bool IsTrusted(in NetAddress server, ReadOnlySpan<byte> serverKey64) => serverKey64.Length == 64;
}
