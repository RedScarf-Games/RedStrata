using System;
using RedStrata.Core.Serialization;

namespace RedStrata.World.Serialization;

/// <summary>Rewrites chunks of older formats into the next one. Ids stay as they are: old worlds stored the numbers of their palette.</summary>
public static class ChunkUpgrade
{
    /// <summary>
    /// Version 1 to 2: the chunk gets the number of its lowest section, which version 1 took from the world, and object
    /// numbers grow from 32 to 64 bits.
    /// </summary>
    /// <param name="chunk">One chunk of version 1.</param>
    /// <param name="lowestSection">Lowest Y of the world that wrote it, divided by 16.</param>
    /// <exception cref="WireFormatException">The bytes are malformed.</exception>
    public static byte[] FromVersion1(ReadOnlySpan<byte> chunk, int lowestSection)
    {
        const int Fixed = 4 + 4 + (4 * 8); // position and stamps
        var r = new ByteReader(chunk);
        if (r.ReadU8() != 1) throw new WireFormatException("not a chunk of version 1");
        using var w = new ByteWriter(chunk.Length + 64);
        w.WriteU8(2);
        w.WriteBytes(r.ReadBytes(Fixed));
        w.WriteVarI32(lowestSection);
        w.WriteVarU32(r.ReadVarU32());

        // Block sections are copied; only their length has to be found.
        int start = r.Position;
        int sections = r.ReadCount(WorldLayout.MaxHeight / WorldLayout.SectionHeight);
        for (int i = 0; i < sections; i++)
        {
            r.ReadVarU32();
            int bits = r.ReadU8();
            if (bits > 16) throw new WireFormatException("palette bit width out of range");
            r.Skip(r.ReadCount(BlockSection.Volume) * sizeof(ushort));
            r.Skip(BlockSection.Volume * bits / 8);
        }

        w.WriteBytes(chunk[start..r.Position]);
        int objects = r.ReadCount(WorldLayout.ChunkColumns * WorldLayout.MaxHeight);
        w.WriteVarU32((uint)objects);
        for (int i = 0; i < objects; i++)
        {
            w.WriteBytes(r.ReadBytes(1 + 1 + 4)); // cell
            w.WriteI64(r.ReadI32());
        }

        w.WriteBytes(r.RemainingSpan); // the overlay did not change
        return w.ToArray();
    }
}
