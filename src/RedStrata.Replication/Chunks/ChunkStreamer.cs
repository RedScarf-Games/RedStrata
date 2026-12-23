using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.World.Voxels;

namespace RedStrata.Replication.Chunks;

/// <summary>Destination for encoded chunk messages. Returns false when the transport refuses the payload.</summary>
public interface IChunkSink
{
    /// <summary>Attempts to queue one message; false stops the current tick without marking it sent.</summary>
    bool TrySend(ReadOnlySpan<byte> payload);
}

/// <summary>Tuning for <see cref="ChunkStreamer"/>.</summary>
public sealed class ChunkStreamerOptions
{
    /// <summary>Chebyshev radius (in chunks) around the focus that is streamed.</summary>
    public int ViewRadius = 4;

    /// <summary>Radius beyond which streamed chunks are unloaded. Must exceed <see cref="ViewRadius"/> (hysteresis).</summary>
    public int UnloadRadius = 6;

    /// <summary>Approximate payload bytes sent per tick. At least one message is sent per tick when pending.</summary>
    public int ByteBudgetPerTick = 64 * 1024;

    /// <summary>
    /// True for a chunk whose saved state the server has in memory. When set, other chunks wait until it does, and a chunk without
    /// edits is announced in a short message, so the client can tell natural terrain from what has not arrived. When null, chunks
    /// without edits are not mentioned.
    /// </summary>
    public Func<ChunkPos, bool>? IsKnown;
}

/// <summary>
/// Server side per-client chunk streaming. Each tick it visits the view square nearest-first
/// (distance, then key). It first sends unload messages for tracked chunks beyond the unload radius, then chunks whose
/// version differs from what this client last received.
/// </summary>
public sealed class ChunkStreamer
{
    private readonly VoxelWorld _world;
    private readonly ChunkStreamerOptions _options;
    private readonly Dictionary<long, ulong> _sent = new();
    private readonly List<Candidate> _candidates = new();
    private readonly List<long> _unload = new();
    private readonly ByteWriter _buffer = new(1024);
    private ulong _order;

    /// <summary>Creates a streamer for one client over <paramref name="world"/>.</summary>
    public ChunkStreamer(VoxelWorld world, ChunkStreamerOptions options)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(options);
        if (options.ViewRadius < 0 || options.UnloadRadius <= options.ViewRadius)
            throw new ArgumentException("UnloadRadius must exceed ViewRadius, which must be non-negative.");
        if (options.ByteBudgetPerTick <= 0)
            throw new ArgumentException("ByteBudgetPerTick must be positive.");
        _world = world;
        _options = options;
    }

    /// <summary>Number of chunks the client is believed to hold.</summary>
    public int TrackedCount => _sent.Count;

    /// <summary>Runs one streaming tick around <paramref name="focus"/>. Returns the number of messages sent.</summary>
    public int Tick(ChunkPos focus, IChunkSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        // Unloads are small and come first, or a channel that stays full of chunks would never take them.
        int count = SendUnloads(focus, sink);
        count += SendChanged(focus, sink);
        return count;
    }

    private int SendChanged(ChunkPos focus, IChunkSink sink)
    {
        int r = _options.ViewRadius;
        _candidates.Clear();
        for (int dz = -r; dz <= r; dz++)
        {
            for (int dx = -r; dx <= r; dx++)
            {
                var pos = new ChunkPos(focus.X + dx, focus.Z + dz);
                _candidates.Add(new Candidate(Math.Max(Math.Abs(dx), Math.Abs(dz)), pos.Key, pos));
            }
        }
        _candidates.Sort();

        int count = 0;
        int sentBytes = 0;
        foreach (Candidate c in _candidates)
        {
            if (_options.IsKnown is not null && !_options.IsKnown(c.Pos))
                continue;
            bool edited = _world.TryGetChunkVersion(c.Pos, out ulong version);
            if (!edited && _options.IsKnown is null)
                continue; // never edited: natural terrain

            if (_sent.TryGetValue(c.Key, out ulong have) && have == version)
                continue;

            // The copy is made only for a chunk that goes out.
            _buffer.Reset();
            ChunkMessages.WriteChunk(_buffer, c.Pos, ++_order, edited ? _world.CaptureChunk(c.Pos) : null);
            int length = _buffer.Length;
            if (count > 0 && sentBytes + length > _options.ByteBudgetPerTick)
                break;
            if (!sink.TrySend(_buffer.WrittenSpan))
                break;

            _sent[c.Key] = version;
            sentBytes += length;
            count++;
        }
        return count;
    }

    private int SendUnloads(ChunkPos focus, IChunkSink sink)
    {
        _unload.Clear();
        foreach (KeyValuePair<long, ulong> entry in _sent)
        {
            ChunkPos p = ChunkPos.FromKey(entry.Key);
            if (Math.Max(Math.Abs(p.X - focus.X), Math.Abs(p.Z - focus.Z)) > _options.UnloadRadius)
                _unload.Add(entry.Key);
        }

        int count = 0;
        foreach (long key in _unload)
        {
            _buffer.Reset();
            ChunkMessages.WriteUnload(_buffer, ChunkPos.FromKey(key), ++_order);
            if (!sink.TrySend(_buffer.WrittenSpan))
                break;
            _sent.Remove(key);
            count++;
        }
        return count;
    }

    private readonly record struct Candidate(int Distance, long Key, ChunkPos Pos) : IComparable<Candidate>
    {
        public int CompareTo(Candidate other)
        {
            int c = Distance.CompareTo(other.Distance);
            return c != 0 ? c : Key.CompareTo(other.Key);
        }
    }
}
