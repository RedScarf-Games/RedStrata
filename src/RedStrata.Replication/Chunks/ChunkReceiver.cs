using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.World;
using RedStrata.World.Serialization;
using RedStrata.World.Voxels;

namespace RedStrata.Replication.Chunks;

/// <summary>
/// Client side chunk application. Applies chunk and unload messages to a <see cref="VoxelWorld"/>, ignores messages that a newer one
/// overtook, and refuses malformed input. How much the server can make it hold is bounded, either by an area or by a number of chunks.
/// </summary>
public sealed class ChunkReceiver
{
    /// <summary>Unloaded chunks whose order is remembered, for older messages that are still on their way. More than one full view.</summary>
    private const int MaxRemembered = 8192;

    /// <summary>Chunks further out have cells that do not fit an int.</summary>
    private const int MaxCoordinate = (int.MaxValue / WorldLayout.ChunkSize) - 1;

    private readonly VoxelWorld _world;
    private readonly int _acceptRadius;
    private readonly int _maxChunks;
    private readonly Dictionary<long, Entry> _entries = new();
    private readonly Queue<(long Key, ulong Order)> _gone = new();
    private ChunkPos _focus;

    /// <summary>Creates a receiver; chunks farther than <paramref name="acceptRadius"/> from the focus are ignored.</summary>
    public ChunkReceiver(VoxelWorld world, int acceptRadius)
        : this(world, acceptRadius, int.MaxValue)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(acceptRadius);
    }

    private ChunkReceiver(VoxelWorld world, int acceptRadius, int maxChunks)
    {
        ArgumentNullException.ThrowIfNull(world);
        _world = world;
        _acceptRadius = acceptRadius;
        _maxChunks = maxChunks;
    }

    /// <summary>
    /// A receiver that takes chunks anywhere, up to a number of them. The server alone knows where the player is at once, for example
    /// after a teleport, so a client that has to show every chunk must not judge by its own focus.
    /// </summary>
    public static ChunkReceiver WithLimit(VoxelWorld world, int maxChunks)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxChunks);
        return new ChunkReceiver(world, -1, maxChunks);
    }

    /// <summary>Number of chunks currently held.</summary>
    public int LoadedCount { get; private set; }

    /// <summary>What was wrong with the first message that was refused for more than its place, null while all were good.</summary>
    public string? Fault { get; private set; }

    /// <summary>Raised after a chunk arrived, changed or left.</summary>
    public event Action<ChunkPos>? Changed;

    /// <summary>True when the state of the chunk arrived and was not unloaded.</summary>
    public bool Holds(ChunkPos pos) => _entries.TryGetValue(pos.Key, out Entry e) && e.Held;

    /// <summary>Sets the chunk the local player is in; used for the accept radius.</summary>
    public void SetFocus(ChunkPos focus) => _focus = focus;

    /// <summary>Applies one chunk-range message. Returns true if world state changed. Never throws on bad input.</summary>
    public bool Apply(ReadOnlySpan<byte> payload)
    {
        if (payload.Length == 0)
            return false;
        try
        {
            if (payload[0] == ChunkMessages.TypeChunk)
                return ApplyChunk(payload);
            if (payload[0] == ChunkMessages.TypeUnload)
                return ApplyUnload(payload);
            Fault ??= "unknown chunk message";
        }
        catch (Exception ex) when (ex is WireFormatException or ArgumentException)
        {
            Fault ??= "malformed chunk message: " + ex.Message;
        }
        return false;
    }

    private bool ApplyChunk(ReadOnlySpan<byte> payload)
    {
        var r = new ByteReader(payload);
        r.ReadU8();
        ChunkPos pos = ReadPos(ref r);
        ulong order = r.ReadU64();
        byte flags = r.ReadU8();
        ReadOnlySpan<byte> blob = r.ReadBlob(ChunkMessages.MaxBlobBytes);
        r.ExpectEnd();
        if (flags > ChunkMessages.FlagBaseOnly)
            throw new WireFormatException("Unknown chunk flags.");
        if (_acceptRadius >= 0 && Math.Max(Math.Abs((long)pos.X - _focus.X), Math.Abs((long)pos.Z - _focus.Z)) > _acceptRadius)
            return false;

        long key = pos.Key;
        _entries.TryGetValue(key, out Entry have);
        if (order <= have.Order)
            return false;
        if (!have.Held && LoadedCount >= _maxChunks)
            throw new WireFormatException("More than " + _maxChunks + " chunks.");

        if (flags == ChunkMessages.FlagBaseOnly)
        {
            if (blob.Length != 0)
                throw new WireFormatException("Base-only chunk carries a blob.");
            _world.UnloadChunk(pos);
        }
        else
        {
            var br = new ByteReader(blob);
            ChunkSerializer.Read(ref br, _world, pos);
            br.ExpectEnd();
        }
        if (!have.Held) LoadedCount++;
        _entries[key] = new Entry(order, true);
        Changed?.Invoke(pos);
        return true;
    }

    private bool ApplyUnload(ReadOnlySpan<byte> payload)
    {
        var r = new ByteReader(payload);
        r.ReadU8();
        ChunkPos pos = ReadPos(ref r);
        ulong order = r.ReadU64();
        r.ExpectEnd();
        _entries.TryGetValue(pos.Key, out Entry have);
        if (order <= have.Order)
            return false;

        // Also when the chunk is not here: its message may still be on the way, and must then not bring it back.
        _entries[pos.Key] = new Entry(order, false);
        _gone.Enqueue((pos.Key, order));
        while (_gone.Count > MaxRemembered)
        {
            (long key, ulong old) = _gone.Dequeue();
            if (_entries.TryGetValue(key, out Entry e) && !e.Held && e.Order == old) _entries.Remove(key);
        }

        if (!have.Held)
            return false;
        LoadedCount--;
        _world.UnloadChunk(pos);
        Changed?.Invoke(pos);
        return true;
    }

    private static ChunkPos ReadPos(ref ByteReader r)
    {
        var pos = new ChunkPos(r.ReadI32(), r.ReadI32());
        if (pos.X is < -MaxCoordinate or > MaxCoordinate || pos.Z is < -MaxCoordinate or > MaxCoordinate)
            throw new WireFormatException("Chunk outside the world.");
        return pos;
    }

    private readonly record struct Entry(ulong Order, bool Held);
}
