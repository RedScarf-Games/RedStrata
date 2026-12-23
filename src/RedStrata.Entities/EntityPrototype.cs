using System;
using System.Runtime.InteropServices;

namespace RedStrata.Entities;

/// <summary>
/// Ordered set of component values used to spawn entities with <see cref="EntityWorld.Spawn(EntityPrototype)"/>.
/// Values are stored as raw bytes; no reflection is used.
/// </summary>
public sealed class EntityPrototype
{
    private int[] _types = new int[4];
    private ulong[] _keys = new ulong[4];
    private int[] _offsets = new int[4];
    private int[] _lengths = new int[4];
    private byte[] _data = new byte[64];
    private int _count;
    private int _dataLength;

    /// <summary>Number of components in the prototype.</summary>
    public int Count => _count;

    /// <summary>Adds a component value. Each component type may appear only once.</summary>
    /// <returns>This prototype, for chaining.</returns>
    public EntityPrototype With<T>(in T value) where T : unmanaged
    {
        int ti = TypeIndex<T>.Value;
        ulong key = TypeKey<T>.Value;
        for (int i = 0; i < _count; i++)
        {
            if (_types[i] == ti)
            {
                throw new ArgumentException("Prototype already contains component " + typeof(T).Name + ".");
            }
        }
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value));
        EnsureCapacity(bytes.Length);
        bytes.CopyTo(_data.AsSpan(_dataLength));
        if (_count == _types.Length)
        {
            Array.Resize(ref _types, _count * 2);
            Array.Resize(ref _keys, _count * 2);
            Array.Resize(ref _offsets, _count * 2);
            Array.Resize(ref _lengths, _count * 2);
        }
        _types[_count] = ti;
        _keys[_count] = key;
        _offsets[_count] = _dataLength;
        _lengths[_count] = bytes.Length;
        _count++;
        _dataLength += bytes.Length;
        return this;
    }

    /// <summary>Type index of the component at position <paramref name="i"/>.</summary>
    internal int TypeAt(int i) => _types[i];

    /// <summary>Stable type key of the component at position <paramref name="i"/>.</summary>
    internal ulong KeyAt(int i) => _keys[i];

    /// <summary>Raw bytes of the component at position <paramref name="i"/>.</summary>
    internal ReadOnlySpan<byte> BytesAt(int i) => new ReadOnlySpan<byte>(_data, _offsets[i], _lengths[i]);

    private void EnsureCapacity(int extra)
    {
        if (_dataLength + extra > _data.Length)
        {
            int size = _data.Length;
            while (size < _dataLength + extra)
            {
                size *= 2;
            }
            Array.Resize(ref _data, size);
        }
    }
}
