using System;
using System.Collections.Generic;

namespace RedStrata.Net.Handshake;

/// <summary>
/// Per-source token bucket for cookie-stage hellos. Bounded to a fixed number of tracked sources;
/// when full, the least-recently-used source is forgotten. Instance state only.
/// </summary>
internal sealed class HandshakeRateLimiter
{
    private sealed class Bucket
    {
        public long Credit;
        public long LastMs;
        public long Used;
    }

    private readonly Dictionary<NetAddress, Bucket> _buckets = new();
    private readonly long _capacityMs;
    private readonly long _refillMs;
    private readonly int _maxSources;
    private long _clock;

    /// <summary>Creates a limiter. Each source may burst <paramref name="burst"/> hellos, then one per <paramref name="refillMs"/>.</summary>
    /// <param name="burst">Maximum burst per source (at least 1).</param>
    /// <param name="refillMs">Milliseconds to regain one token (at least 1).</param>
    /// <param name="maxSources">Maximum tracked sources (at least 1).</param>
    public HandshakeRateLimiter(int burst = 4, int refillMs = 250, int maxSources = 4096)
    {
        if (burst < 1) throw new ArgumentOutOfRangeException(nameof(burst));
        if (refillMs < 1) throw new ArgumentOutOfRangeException(nameof(refillMs));
        if (maxSources < 1) throw new ArgumentOutOfRangeException(nameof(maxSources));
        _refillMs = refillMs;
        _capacityMs = (long)burst * refillMs;
        _maxSources = maxSources;
    }

    /// <summary>Attempts to spend one token for <paramref name="from"/>. Returns false when over the limit.</summary>
    public bool TryAcquire(NetAddress from, long nowMs)
    {
        long tick = ++_clock;
        if (!_buckets.TryGetValue(from, out Bucket? bucket))
        {
            if (_buckets.Count >= _maxSources)
            {
                EvictLeastRecent();
            }
            bucket = new Bucket { Credit = _capacityMs, LastMs = nowMs, Used = tick };
            _buckets[from] = bucket;
        }
        else
        {
            long elapsed = nowMs - bucket.LastMs;
            if (elapsed > 0)
            {
                long gained = bucket.Credit + elapsed;
                bucket.Credit = gained > _capacityMs || gained < 0 ? _capacityMs : gained;
            }
            bucket.LastMs = nowMs;
            bucket.Used = tick;
        }

        if (bucket.Credit < _refillMs)
        {
            return false;
        }
        bucket.Credit -= _refillMs;
        return true;
    }

    private void EvictLeastRecent()
    {
        NetAddress oldest = default;
        long oldestUsed = long.MaxValue;
        bool found = false;
        foreach (KeyValuePair<NetAddress, Bucket> pair in _buckets)
        {
            if (pair.Value.Used < oldestUsed)
            {
                oldestUsed = pair.Value.Used;
                oldest = pair.Key;
                found = true;
            }
        }
        if (found)
        {
            _buckets.Remove(oldest);
        }
    }
}
