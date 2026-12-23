using System;
using System.Runtime.InteropServices;

namespace RedStrata.Entities;

/// <summary>Handle to an entity that a <see cref="CommandBuffer"/> will create on playback.</summary>
public readonly struct PendingEntity
{
    /// <summary>Position in the buffer's pending list.</summary>
    internal readonly int Id;

    internal PendingEntity(int id) => Id = id;
}

/// <summary>
/// Records structural changes during iteration and applies them in recording order via <see cref="Playback"/>.
/// </summary>
public sealed class CommandBuffer
{
    private enum Kind : byte { Create, Destroy, Add, Remove, Set }

    private struct Op
    {
        public Kind Kind;
        public Entity Target;
        public int PendingTarget;
        public int Type;
        public ulong Key;
        public int Offset;
        public int Length;
    }

    private Op[] _ops = new Op[16];
    private int _opCount;
    private byte[] _data = new byte[256];
    private int _dataLength;
    private int _pendingCount;
    private Entity[] _resolved = new Entity[8];

    /// <summary>Number of recorded commands.</summary>
    public int Count => _opCount;

    /// <summary>Records creation of an entity. Use the returned handle in later commands and with <see cref="Resolve"/>.</summary>
    public PendingEntity Create()
    {
        var p = new PendingEntity(_pendingCount++);
        Push(Kind.Create, default, p.Id, 0, 0UL, default);
        return p;
    }

    /// <summary>Records destruction of an entity.</summary>
    public void Destroy(Entity e) => Push(Kind.Destroy, e, -1, 0, 0UL, default);

    /// <summary>Records destruction of a pending entity.</summary>
    public void Destroy(PendingEntity p) => Push(Kind.Destroy, default, p.Id, 0, 0UL, default);

    /// <summary>Records adding a component.</summary>
    public void Add<T>(Entity e, in T value) where T : unmanaged => Push(Kind.Add, e, -1, TypeIndex<T>.Value, TypeKey<T>.Value, Bytes(in value));

    /// <summary>Records adding a component to a pending entity.</summary>
    public void Add<T>(PendingEntity p, in T value) where T : unmanaged => Push(Kind.Add, default, p.Id, TypeIndex<T>.Value, TypeKey<T>.Value, Bytes(in value));

    /// <summary>Records removing a component.</summary>
    public void Remove<T>(Entity e) where T : unmanaged => Push(Kind.Remove, e, -1, TypeIndex<T>.Value, TypeKey<T>.Value, default);

    /// <summary>Records removing a component from a pending entity.</summary>
    public void Remove<T>(PendingEntity p) where T : unmanaged => Push(Kind.Remove, default, p.Id, TypeIndex<T>.Value, TypeKey<T>.Value, default);

    /// <summary>Records setting a component, adding it when absent.</summary>
    public void Set<T>(Entity e, in T value) where T : unmanaged => Push(Kind.Set, e, -1, TypeIndex<T>.Value, TypeKey<T>.Value, Bytes(in value));

    /// <summary>Records setting a component on a pending entity, adding it when absent.</summary>
    public void Set<T>(PendingEntity p, in T value) where T : unmanaged => Push(Kind.Set, default, p.Id, TypeIndex<T>.Value, TypeKey<T>.Value, Bytes(in value));

    /// <summary>Applies all recorded commands to <paramref name="world"/> in recording order, then clears the buffer.</summary>
    public void Playback(EntityWorld world)
    {
        if (_resolved.Length < _pendingCount)
        {
            _resolved = new Entity[Math.Max(_pendingCount, _resolved.Length * 2)];
        }
        for (int i = 0; i < _opCount; i++)
        {
            ref Op op = ref _ops[i];
            Entity target = op.PendingTarget >= 0 ? _resolved[op.PendingTarget] : op.Target;
            switch (op.Kind)
            {
                case Kind.Create:
                    _resolved[op.PendingTarget] = world.Create();
                    break;
                case Kind.Destroy:
                    world.Destroy(target);
                    break;
                case Kind.Add:
                    world.AddRaw(target, op.Type, op.Key, new ReadOnlySpan<byte>(_data, op.Offset, op.Length));
                    break;
                case Kind.Remove:
                    world.RemoveRaw(target, op.Type);
                    break;
                case Kind.Set:
                    world.SetRaw(target, op.Type, op.Key, new ReadOnlySpan<byte>(_data, op.Offset, op.Length));
                    break;
            }
        }
        Clear();
    }

    /// <summary>Entity created for a pending handle. Valid after <see cref="Playback"/> has run that create.</summary>
    public Entity Resolve(PendingEntity p)
    {
        if (p.Id < 0 || p.Id >= _resolved.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(p));
        }
        return _resolved[p.Id];
    }

    /// <summary>Discards all recorded commands without applying them.</summary>
    public void Clear()
    {
        _opCount = 0;
        _dataLength = 0;
        _pendingCount = 0;
    }

    private void Push(Kind kind, Entity target, int pending, int type, ulong key, ReadOnlySpan<byte> bytes)
    {
        if (_opCount == _ops.Length)
        {
            Array.Resize(ref _ops, _ops.Length * 2);
        }
        int offset = _dataLength;
        if (bytes.Length > 0)
        {
            while (_dataLength + bytes.Length > _data.Length)
            {
                Array.Resize(ref _data, _data.Length * 2);
            }
            bytes.CopyTo(_data.AsSpan(_dataLength));
            _dataLength += bytes.Length;
        }
        _ops[_opCount++] = new Op
        {
            Kind = kind,
            Target = target,
            PendingTarget = pending,
            Type = type,
            Key = key,
            Offset = offset,
            Length = bytes.Length,
        };
    }

    private static ReadOnlySpan<byte> Bytes<T>(in T value) where T : unmanaged =>
        MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value));
}
