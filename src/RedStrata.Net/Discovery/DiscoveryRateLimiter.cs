using System;

namespace RedStrata.Net.Discovery;

/// <summary>
/// Per-source token bucket with a bounded table. When the table is full the least recently
/// refilled entry is evicted, so memory use stays fixed regardless of how many sources probe.
/// </summary>
internal sealed class DiscoveryRateLimiter
{
    private readonly int _capacity;
    private readonly long _refillMs;
    private readonly ulong[] _keys;
    private readonly int[] _tokens;
    private readonly long[] _lastMs;
    private int _count;

    /// <summary>Creates a limiter allowing bursts of <paramref name="capacity"/> and one token per <paramref name="refillMs"/>.</summary>
    public DiscoveryRateLimiter(int capacity, long refillMs, int maxEntries)
    {
        if (capacity < 1 || refillMs < 1 || maxEntries < 1)
            throw new ArgumentOutOfRangeException(nameof(capacity), "Rate limiter parameters must be positive.");
        _capacity = capacity;
        _refillMs = refillMs;
        _keys = new ulong[maxEntries];
        _tokens = new int[maxEntries];
        _lastMs = new long[maxEntries];
    }

    /// <summary>Takes one token for <paramref name="key"/> at time <paramref name="nowMs"/>. Returns false when limited.</summary>
    public bool TryTake(ulong key, long nowMs)
    {
        int idx = Find(key);
        if (idx < 0) idx = Insert(key, nowMs);
        else Refill(idx, nowMs);

        if (_tokens[idx] <= 0) return false;
        _tokens[idx]--;
        return true;
    }

    private int Find(ulong key)
    {
        for (int i = 0; i < _count; i++)
            if (_keys[i] == key) return i;
        return -1;
    }

    private void Refill(int idx, long nowMs)
    {
        long elapsed = nowMs - _lastMs[idx];
        if (elapsed < 0) elapsed = 0;
        long add = elapsed / _refillMs;
        if (add <= 0) return;
        _tokens[idx] = (int)Math.Min(_capacity, _tokens[idx] + add);
        _lastMs[idx] = nowMs;
    }

    private int Insert(ulong key, long nowMs)
    {
        int idx;
        if (_count < _keys.Length)
        {
            idx = _count++;
        }
        else
        {
            idx = 0;
            for (int i = 1; i < _count; i++)
                if (_lastMs[i] < _lastMs[idx]) idx = i;
        }
        _keys[idx] = key;
        _tokens[idx] = _capacity;
        _lastMs[idx] = nowMs;
        return idx;
    }
}
