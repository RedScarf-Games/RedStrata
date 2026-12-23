using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;

namespace RedStrata.Mcp.Server;

/// <summary>Per-client protocol state: negotiated version and in-flight requests (for cancellation).</summary>
public sealed class McpSession
{
    private const int MaxPending = 256;

    private readonly object _gate = new();
    private readonly Dictionary<string, CancellationTokenSource> _pending = new(StringComparer.Ordinal);
    private volatile string? _protocolVersion;

    private McpSession(string id) => Id = id;

    /// <summary>Opaque session id (128 random bits, hex).</summary>
    public string Id { get; }

    /// <summary>Negotiated protocol version, or null before initialize succeeds.</summary>
    public string? ProtocolVersion => _protocolVersion;

    /// <summary>True once initialize has succeeded.</summary>
    public bool Initialized => _protocolVersion is not null;

    /// <summary>Creates a session with a fresh random id.</summary>
    public static McpSession Create() => new(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));

    internal void SetProtocolVersion(string version) => _protocolVersion = version;

    internal bool TryAddPending(string key, CancellationTokenSource cts)
    {
        lock (_gate)
        {
            if (_pending.Count >= MaxPending || _pending.ContainsKey(key)) return false;
            _pending[key] = cts;
            return true;
        }
    }

    internal void RemovePending(string key)
    {
        lock (_gate) _pending.Remove(key);
    }

    internal void CancelPending(string rawRequestId)
    {
        lock (_gate)
        {
            if (_pending.TryGetValue(rawRequestId, out CancellationTokenSource? cts)) cts.Cancel();
        }
    }

    /// <summary>Cancels every in-flight request of this session (used on session termination).</summary>
    public void CancelAll()
    {
        lock (_gate)
        {
            foreach (CancellationTokenSource cts in _pending.Values) cts.Cancel();
        }
    }
}
