using System;
using RedStrata.Core.Determinism;

namespace RedStrata.World.Generation;

/// <summary>
/// Bounded, direct-mapped cache of 2D feature values keyed by a packed (x, z) long. Thread-safe through 16 lock
/// shards. The compute callback runs outside the lock; because computations are pure, two racing threads
/// store identical values, so results never depend on timing. One instance per generated field.
/// </summary>
public sealed class SharedCache2D<T> where T : struct
{
    private const int ShardBits = 4;
    private const int Shards = 1 << ShardBits;

    private readonly object[] _locks = new object[Shards];
    private readonly long[][] _keys = new long[Shards][];
    private readonly T[][] _values = new T[Shards][];
    private readonly bool[][] _valid = new bool[Shards][];
    private readonly int _mask;

    public SharedCache2D(int capacity = 4096)
    {
        if (capacity < Shards || (capacity & (capacity - 1)) != 0)
            throw new ArgumentException("Capacity must be a power of two of at least 16.", nameof(capacity));
        int perShard = capacity / Shards;
        _mask = perShard - 1;
        for (int i = 0; i < Shards; i++)
        {
            _locks[i] = new object();
            _keys[i] = new long[perShard];
            _values[i] = new T[perShard];
            _valid[i] = new bool[perShard];
        }
    }

    public int Capacity => Shards * (_mask + 1);

    public T GetOrAdd(long key, Func<long, T> compute)
    {
        ArgumentNullException.ThrowIfNull(compute);
        ulong h = Hash64.Mix(0x2DCAC4E5UL, key);
        int shard = (int)(h & (Shards - 1));
        int slot = (int)((h >> ShardBits) & (ulong)_mask);
        lock (_locks[shard])
        {
            if (_valid[shard][slot] && _keys[shard][slot] == key) return _values[shard][slot];
        }
        T value = compute(key);
        lock (_locks[shard])
        {
            _keys[shard][slot] = key;
            _values[shard][slot] = value;
            _valid[shard][slot] = true;
        }
        return value;
    }

    public void Clear()
    {
        for (int i = 0; i < Shards; i++)
        {
            lock (_locks[i]) Array.Clear(_valid[i]);
        }
    }
}
