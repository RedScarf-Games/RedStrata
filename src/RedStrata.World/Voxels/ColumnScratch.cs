using System;

namespace RedStrata.World.Voxels;

/// <summary>The terrain of one column cell by cell, counted from the lowest cell of the layout. For edits.</summary>
internal sealed class ColumnScratch
{
    public readonly MaterialId[] Materials;
    public readonly MaterialId[] Fluids;

    /// <summary><see cref="TerrainSpan.Fill"/> as it is stored, also for a material that is not layered any more.</summary>
    public readonly byte[] Fills;

    public ColumnScratch(int height)
    {
        Materials = new MaterialId[height];
        Fluids = new MaterialId[height];
        Fills = new byte[height];
    }

    public int Height => Materials.Length;

    /// <summary>True when no land lies on cell <paramref name="i"/>.</summary>
    public bool IsOpen(int i) => i + 1 == Materials.Length || Materials[i + 1].IsAir;

    /// <summary>Drops the fill of land that something lies on, and of cells without land.</summary>
    public void CloseCovered()
    {
        for (int i = 0; i < Fills.Length; i++)
        {
            if (Fills[i] != 0 && (Materials[i].IsAir || !IsOpen(i))) Fills[i] = 0;
        }
    }

    public bool SameCell(ColumnScratch other, int i) =>
        Materials[i] == other.Materials[i] && Fluids[i] == other.Fluids[i] && Fills[i] == other.Fills[i];

    public bool SameAs(ColumnScratch other) => Materials.AsSpan().SequenceEqual(other.Materials)
        && Fluids.AsSpan().SequenceEqual(other.Fluids) && Fills.AsSpan().SequenceEqual(other.Fills);

    public void Clear()
    {
        Array.Clear(Materials);
        Array.Clear(Fluids);
        Array.Clear(Fills);
    }

    public void Set(int i, MaterialId material, MaterialId fluid, byte fill)
    {
        Materials[i] = material;
        Fluids[i] = fluid;
        Fills[i] = fill;
    }

    /// <summary>Writes a span into cleared cells.</summary>
    public void Set(WorldLayout layout, TerrainSpan span)
    {
        int start = span.Bottom - layout.MinY;
        Materials.AsSpan(start, span.Height).Fill(span.Material);
        Fluids.AsSpan(start, span.Height).Fill(span.Fluid);
        Fills[start + span.Height - 1] = span.Fill;
    }
}
