using System;
using System.Security.Cryptography;
using System.Collections.Generic;
using RedStrata.Net;

namespace RedStrata.Net.Security;

/// <summary>
/// Trust-on-first-use: the first key seen for an address is remembered; later keys must match it.
/// Not thread-safe; intended for one host's client code.
/// </summary>
public sealed class TofuTrustStore : ITrustStore
{
    private readonly Dictionary<NetAddress, byte[]> _known = new();
    private readonly Action<NetAddress, ReadOnlyMemory<byte>>? _persist;

    /// <summary>Creates a store. <paramref name="persist"/> is called when a new key is learned.</summary>
    public TofuTrustStore(Action<NetAddress, ReadOnlyMemory<byte>>? persist = null)
    {
        _persist = persist;
    }

    /// <summary>Number of addresses with a remembered key.</summary>
    public int Count => _known.Count;

    /// <summary>Loads a previously persisted key without invoking the persist callback.</summary>
    public void Remember(in NetAddress server, ReadOnlySpan<byte> serverKey64)
    {
        if (serverKey64.Length != 64) throw new ArgumentException("Key must be 64 bytes.", nameof(serverKey64));
        _known[server] = serverKey64.ToArray();
    }

    /// <inheritdoc/>
    public bool IsTrusted(in NetAddress server, ReadOnlySpan<byte> serverKey64)
    {
        if (serverKey64.Length != 64) return false;
        if (_known.TryGetValue(server, out var existing))
        {
            return CryptographicOperations.FixedTimeEquals(serverKey64, existing);
        }

        byte[] copy = serverKey64.ToArray();
        _known[server] = copy;
        _persist?.Invoke(server, copy);
        return true;
    }
}
