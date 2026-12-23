using System;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.World;
using RedStrata.World.Serialization;
using RedStrata.World.Voxels;

namespace RedStrata.Replication.Chunks;

/// <summary>Wire message type bytes and codecs for chunk streaming (range 0x10-0x1F).</summary>
public static class ChunkMessages
{
    /// <summary>
    /// Chunk state message: [type][i32 x][i32 z][u64 order][u8 flags][varint blob len][blob]. The order rises with each message of
    /// a connection. The channel does not keep the order, so the receiver compares it and ignores what is older.
    /// </summary>
    public const byte TypeChunk = 0x10;

    /// <summary>Unload message: [type][i32 x][i32 z][u64 order].</summary>
    public const byte TypeUnload = 0x11;

    /// <summary>Flag: chunk is empty and equals natural base terrain; blob is absent.</summary>
    public const byte FlagBaseOnly = 1;

    /// <summary>Upper bound on a chunk blob accepted from the network.</summary>
    public const int MaxBlobBytes = 1 << 20;

    /// <summary>Version of a snapshot: the newest stamp across all layers (0 when never changed).</summary>
    public static ulong VersionOf(ChunkSnapshot snapshot)
    {
        ulong v = snapshot.Stamp(ChunkLayers.Terrain);
        v = Math.Max(v, snapshot.Stamp(ChunkLayers.Blocks));
        v = Math.Max(v, snapshot.Stamp(ChunkLayers.Fluid));
        return Math.Max(v, snapshot.Stamp(ChunkLayers.Objects));
    }

    /// <summary>Writes a full or base-only chunk message into <paramref name="w"/>.</summary>
    public static void WriteChunk(ByteWriter w, ChunkPos pos, ulong order, ChunkSnapshot? snapshot)
    {
        w.WriteU8(TypeChunk);
        w.WriteI32(pos.X);
        w.WriteI32(pos.Z);
        w.WriteU64(order);
        if (snapshot is null || ChunkSerializer.IsEmpty(snapshot))
        {
            w.WriteU8(FlagBaseOnly);
            w.WriteVarU32(0);
            return;
        }
        using var blob = new ByteWriter(1024);
        ChunkSerializer.Write(snapshot, blob);
        w.WriteU8(0);
        w.WriteBlob(blob.WrittenSpan);
    }

    /// <summary>Writes an unload message for <paramref name="pos"/>.</summary>
    public static void WriteUnload(ByteWriter w, ChunkPos pos, ulong order)
    {
        w.WriteU8(TypeUnload);
        w.WriteI32(pos.X);
        w.WriteI32(pos.Z);
        w.WriteU64(order);
    }
}
