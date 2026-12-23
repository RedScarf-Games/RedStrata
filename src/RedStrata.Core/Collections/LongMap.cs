using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RedStrata.Core.Determinism;

namespace RedStrata.Core.Collections;

/// <summary>
/// Open-addressing hash map from <see cref="long"/> keys (packed coordinates) to values, with linear probing and
/// backward-shift deletion. No allocation per entry; iteration order depends only on the sequence of operations,
/// so it is deterministic. Not thread-safe.
/// </summary>
public sealed class LongMap<T>
{
    private long[] _keys;
    private T[] _values;
    private bool[] _used;
    private int _mask;
    private int _count;
    private int _growAt;

    public LongMap(int capacity = 16)
    {
        int size = Mathematics.MathX.NextPowerOfTwo(Math.Max(4, (int)(capacity / 0.7) + 1));
        _keys = new long[size];
        _values = new T[size];
        _used = new bool[size];
        _mask = size - 1;
        _growAt = (int)(size * 0.7);
    }

    public int Count => _count;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Slot(long key) => (int)Hash64.Finalize((ulong)key) & _mask;

    public bool ContainsKey(long key) => Find(key) >= 0;

    public bool TryGetValue(long key, out T value)
    {
        int i = Find(key);
        if (i >= 0)
        {
            value = _values[i];
            return true;
        }
        value = default!;
        return false;
    }

    /// <summary>Reference to the value for <paramref name="key"/>, or a null reference when absent.</summary>
    public ref T GetValueRefOrNullRef(long key)
    {
        int i = Find(key);
        if (i < 0) return ref Unsafe.NullRef<T>();
        return ref _values[i];
    }

    /// <summary>Reference to the value for <paramref name="key"/>, inserting <c>default</c> if absent.</summary>
    public ref T GetValueRefOrAddDefault(long key, out bool existed)
    {
        int i = Find(key);
        if (i >= 0)
        {
            existed = true;
            return ref _values[i];
        }
        if (_count >= _growAt) Grow();
        i = Slot(key);
        while (_used[i]) i = (i + 1) & _mask;
        _used[i] = true;
        _keys[i] = key;
        _values[i] = default!;
        _count++;
        existed = false;
        return ref _values[i];
    }

    public T this[long key]
    {
        get
        {
            int i = Find(key);
            if (i < 0) throw new KeyNotFoundException($"Key {key} not found.");
            return _values[i];
        }
        set => GetValueRefOrAddDefault(key, out _) = value;
    }

    public bool Remove(long key)
    {
        int i = Find(key);
        if (i < 0) return false;
        // Backward-shift deletion keeps probe chains intact without tombstones.
        int j = i;
        while (true)
        {
            j = (j + 1) & _mask;
            if (!_used[j]) break;
            int home = Slot(_keys[j]);
            bool between = i <= j ? (home > i && home <= j) : (home > i || home <= j);
            if (between) continue;
            _keys[i] = _keys[j];
            _values[i] = _values[j];
            i = j;
        }
        _used[i] = false;
        _keys[i] = 0;
        _values[i] = default!;
        _count--;
        return true;
    }

    public void Clear()
    {
        Array.Clear(_used);
        Array.Clear(_keys);
        Array.Clear(_values);
        _count = 0;
    }

    private int Find(long key)
    {
        int i = Slot(key);
        while (_used[i])
        {
            if (_keys[i] == key) return i;
            i = (i + 1) & _mask;
        }
        return -1;
    }

    private void Grow()
    {
        long[] oldKeys = _keys;
        T[] oldValues = _values;
        bool[] oldUsed = _used;
        int size = oldKeys.Length * 2;
        _keys = new long[size];
        _values = new T[size];
        _used = new bool[size];
        _mask = size - 1;
        _growAt = (int)(size * 0.7);
        _count = 0;
        for (int i = 0; i < oldKeys.Length; i++)
        {
            if (!oldUsed[i]) continue;
            GetValueRefOrAddDefault(oldKeys[i], out _) = oldValues[i];
        }
    }

    public Enumerator GetEnumerator() => new(this);

    /// <summary>Allocation-free enumerator over (key, value) pairs.</summary>
    public struct Enumerator
    {
        private readonly LongMap<T> _map;
        private int _index;

        internal Enumerator(LongMap<T> map)
        {
            _map = map;
            _index = -1;
        }

        public bool MoveNext()
        {
            while (++_index < _map._used.Length)
            {
                if (_map._used[_index]) return true;
            }
            return false;
        }

        public readonly KeyValuePair<long, T> Current => new(_map._keys[_index], _map._values[_index]);
    }
}
