using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace RedStrata.Entities;

public sealed partial class EntityWorld
{
    /// <summary>Adds component <typeparamref name="T"/> with its default value. Zero-size tags are stored as one byte.</summary>
    public void Add<T>(Entity e) where T : unmanaged
    {
        T value = default;
        AddRaw(e, RegisterType<T>(), TypeKey<T>.Value, BytesOf(in value));
    }

    /// <summary>Adds component <typeparamref name="T"/> with the given value.</summary>
    public void Add<T>(Entity e, in T value) where T : unmanaged =>
        AddRaw(e, RegisterType<T>(), TypeKey<T>.Value, BytesOf(in value));

    /// <summary>Removes component <typeparamref name="T"/>; the other components are preserved.</summary>
    public void Remove<T>(Entity e) where T : unmanaged => RemoveRaw(e, RegisterType<T>());

    /// <summary>Overwrites component <typeparamref name="T"/>, adding it when absent.</summary>
    public void Set<T>(Entity e, in T value) where T : unmanaged =>
        SetRaw(e, RegisterType<T>(), TypeKey<T>.Value, BytesOf(in value));

    /// <summary>True when the live entity has component <typeparamref name="T"/>.</summary>
    public bool Has<T>(Entity e) where T : unmanaged =>
        IsAlive(e) && _archOf[e.Index]!.Has(TypeIndex<T>.Value);

    /// <summary>
    /// Reference to component <typeparamref name="T"/> of a live entity. Writes through this ref do not bump
    /// change versions; use a query Write or <see cref="Set{T}(Entity, in T)"/> for tracked writes.
    /// </summary>
    public ref T Get<T>(Entity e) where T : unmanaged
    {
        Archetype a = RequireAlive(e);
        int col = a.ColumnOf(TypeIndex<T>.Value);
        if (col < 0)
        {
            throw new InvalidOperationException("Entity " + e + " has no component " + typeof(T).Name + ".");
        }
        return ref ColumnRef<T>(_chunkOf[e.Index]!.Columns[col], _rowOf[e.Index]);
    }

    /// <summary>Copies component <typeparamref name="T"/> out when the entity has it.</summary>
    public bool TryGet<T>(Entity e, out T value) where T : unmanaged
    {
        if (Has<T>(e))
        {
            value = Get<T>(e);
            return true;
        }
        value = default;
        return false;
    }

    internal void AddRaw(Entity e, int ti, ulong key, ReadOnlySpan<byte> data)
    {
        Archetype src = RequireAlive(e);
        if (src.Has(ti))
        {
            throw new InvalidOperationException("Entity " + e + " already has component type " + ti + ".");
        }
        RegisterRaw(ti, key, data.Length);
        ValidateIds(ti, data);
        MoveEntity(e, AddTarget(src, ti));
        WriteColumn(e, ti, data);
        BindIds(e, ti, data);
    }

    internal void RemoveRaw(Entity e, int ti)
    {
        Archetype src = RequireAlive(e);
        if (!src.Has(ti))
        {
            throw new InvalidOperationException("Entity " + e + " has no component type " + ti + ".");
        }
        ForgetIdsFor(e, ti);
        MoveEntity(e, RemoveTarget(src, ti));
    }

    internal void SetRaw(Entity e, int ti, ulong key, ReadOnlySpan<byte> data)
    {
        Archetype a = RequireAlive(e);
        if (!a.Has(ti))
        {
            AddRaw(e, ti, key, data);
            return;
        }
        ValidateIds(ti, data);
        ForgetIdsFor(e, ti);
        WriteColumn(e, ti, data);
        BindIds(e, ti, data);
    }

    private void WriteColumn(Entity e, int ti, ReadOnlySpan<byte> data)
    {
        Archetype a = _archOf[e.Index]!;
        int col = a.ColumnOf(ti);
        int size = a.Sizes[col];
        Chunk c = _chunkOf[e.Index]!;
        data.CopyTo(c.Columns[col].AsSpan(_rowOf[e.Index] * size, size));
        c.Versions[col] = _version;
    }

    private static ReadOnlySpan<byte> BytesOf<T>(in T value) where T : unmanaged =>
        MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.AsRef(in value), 1));

    private static ref T ColumnRef<T>(byte[] column, int row) where T : unmanaged =>
        ref Unsafe.As<byte, T>(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(column), row * Unsafe.SizeOf<T>()));
}
