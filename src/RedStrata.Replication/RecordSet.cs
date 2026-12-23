using System;
using RedStrata.Core.Collections;
using RedStrata.Core.Serialization;

namespace RedStrata.Replication;

/// <summary>
/// The (netId, codec) component records of one decoded packet, with their encoded values stored in a single byte arena.
/// </summary>
internal sealed class RecordSet
{
    /// <summary>A component record: owner entity, codec, version and arena range.</summary>
    internal struct Record
    {
        public uint NetId;
        public byte CodecId;
        public ushort Version;
        public int Offset;
        public int Length;
    }

    private byte[] _arena = new byte[1024];
    private int _arenaLength;
    private Record[] _records = new Record[64];
    private readonly LongMap<int> _index = new(64);
    private readonly LongMap<int> _entities = new(64);

    /// <summary>Number of component records.</summary>
    public int Count { get; private set; }

    /// <summary>Empties the set; keeps capacity.</summary>
    public void Clear()
    {
        _arenaLength = 0;
        Count = 0;
        _index.Clear();
        _entities.Clear();
    }

    /// <summary>Appends a record. Throws <see cref="WireFormatException"/> on a duplicate (netId, codec).</summary>
    public void Add(uint netId, byte codecId, ushort version, ReadOnlySpan<byte> value)
    {
        long key = ((long)netId << 8) | codecId;
        ref int slot = ref _index.GetValueRefOrAddDefault(key, out bool existed);
        if (existed) throw new WireFormatException("Duplicate component record in snapshot.");
        if (Count == _records.Length) Array.Resize(ref _records, _records.Length * 2);
        if (_arenaLength + value.Length > _arena.Length)
            Array.Resize(ref _arena, Math.Max(_arena.Length * 2, _arenaLength + value.Length));
        value.CopyTo(_arena.AsSpan(_arenaLength));
        _records[Count] = new Record { NetId = netId, CodecId = codecId, Version = version, Offset = _arenaLength, Length = value.Length };
        slot = Count;
        Count++;
        _arenaLength += value.Length;
        _entities[netId] = 1;
    }

    /// <summary>True when the set holds at least one record for the entity.</summary>
    public bool ContainsEntity(uint netId) => _entities.ContainsKey(netId);

    /// <summary>True when the set holds the record of the codec for the entity.</summary>
    public bool Contains(uint netId, byte codecId) => _index.ContainsKey(((long)netId << 8) | codecId);

    /// <summary>Record at index <paramref name="i"/>.</summary>
    public Record At(int i) => _records[i];

    /// <summary>Encoded value bytes of a record owned by this set.</summary>
    public ReadOnlySpan<byte> BytesOf(in Record record) => _arena.AsSpan(record.Offset, record.Length);
}
