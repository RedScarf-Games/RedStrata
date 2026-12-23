using System;
using RedStrata.Testing;

namespace RedStrata.World.Tests;

public sealed class WorldLayoutTests
{
    [Test]
    public void StandardLayoutHasSectionsAndFloorDivision()
    {
        var layout = WorldLayout.Standard;
        Assert.Equal(-64, layout.MinY);
        Assert.Equal(192, layout.MaxY);
        Assert.Equal(16, layout.SectionCount);
        Assert.Equal(-1, WorldLayout.CellToChunkCoord(-1));
        Assert.Equal(-1, WorldLayout.CellToChunkCoord(-16));
        Assert.Equal(-2, WorldLayout.CellToChunkCoord(-17));
        Assert.Equal(15, WorldLayout.CellToLocal(-1));
    }

    [Test]
    public void RejectsInvalidLayouts()
    {
        Assert.Throws<ArgumentException>(() => new WorldLayout(-60, 192));
        Assert.Throws<ArgumentException>(() => new WorldLayout(32, 32));
    }
}

public sealed class TerrainSpanTests
{
    [Test]
    public void PackRoundTrip()
    {
        var span = TerrainSpan.Make(-64, 192, new MaterialId(7), new MaterialId(9));
        Assert.Equal(-64, span.Bottom);
        Assert.Equal(192, span.Top);
        Assert.Equal(7, span.Material.Value);
        Assert.Equal(9, span.Fluid.Value);
    }

    [Test]
    public void RejectsEmptySpans()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TerrainSpan.Make(5, 5, default, default));
    }
}

public sealed class ColumnOverlayTests
{
    [Test]
    public void SetRevertAndReuseArena()
    {
        var overlay = new ColumnOverlay();
        var a = new[] { TerrainSpan.Make(0, 10, new MaterialId(1), default), TerrainSpan.Make(20, 30, new MaterialId(2), default) };
        overlay.SetSpans(3, a);
        Assert.True(overlay.HasRecord(3));
        Assert.Equal(1, overlay.RecordCount);
        Assert.True(overlay.TryGetSpanAt(3, 25, out var hit));
        Assert.Equal(2, hit.Material.Value);
        Assert.False(overlay.TryGetSpanAt(3, 15, out _));

        int used = overlay.ArenaUsed;
        overlay.Remove(3);
        Assert.False(overlay.HasRecord(3));
        Assert.Equal(0, overlay.RecordCount);

        overlay.SetSpans(9, a);
        Assert.Equal(used, overlay.ArenaUsed);
    }

    [Test]
    public void RejectsOverlappingSpans()
    {
        var overlay = new ColumnOverlay();
        var bad = new[] { TerrainSpan.Make(0, 10, default, default), TerrainSpan.Make(5, 12, default, default) };
        Assert.Throws<ArgumentException>(() => overlay.SetSpans(0, bad));
    }
}

public sealed class BlockSectionTests
{
    [Test]
    public void PaletteGrowsBitWidth()
    {
        var section = new BlockSection();
        Assert.Equal(0, section.BitsPerEntry);
        Assert.True(section.IsUniform);

        section[0, 0, 0] = new BlockStateId(5);
        Assert.Equal(1, section.BitsPerEntry);
        Assert.Equal(new BlockStateId(5), section[0, 0, 0]);
        Assert.True(section[1, 0, 0].IsNone);

        for (ushort i = 10; i < 30; i++) section.Set(i, new BlockStateId(i));
        Assert.Equal(8, section.BitsPerEntry);
        Assert.Equal(new BlockStateId(5), section[0, 0, 0]);
        Assert.Equal(new BlockStateId(29), section.Get(29));
        Assert.Equal(21, section.CountNonNone());
    }

    [Test]
    public void BitsForPaletteSizes()
    {
        Assert.Equal(0, BlockSection.BitsFor(1));
        Assert.Equal(1, BlockSection.BitsFor(2));
        Assert.Equal(2, BlockSection.BitsFor(3));
        Assert.Equal(4, BlockSection.BitsFor(9));
        Assert.Equal(8, BlockSection.BitsFor(17));
        Assert.Equal(16, BlockSection.BitsFor(257));
    }
}

public sealed class CellIndexTests
{
    [Test]
    public void AddGetRemoveAcrossChunks()
    {
        var index = new CellIndex();
        Assert.True(index.Add(-1, 0, -17, 5));
        Assert.True(index.Add(15, 3, 15, 5));
        Assert.Equal(5, index.Get(-1, 0, -17));
        Assert.Equal(0, index.Get(-1, 1, -17));
        Assert.Equal(2, index.Count);
        Assert.True(index.Remove(-1, 0, -17, 5));
        Assert.False(index.IsOccupied(-1, 0, -17));
        Assert.Equal(1, index.Count);
    }

    [Test]
    public void RejectsConflictAndRemovalByWrongEntity()
    {
        var index = new CellIndex();
        Assert.True(index.Add(0, 0, 0, 1));
        Assert.False(index.Add(0, 0, 0, 2));
        Assert.False(index.Remove(0, 0, 0, 2));
        Assert.True(index.IsOccupied(0, 0, 0));
    }

    [Test]
    public void RejectsZeroEntity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CellIndex().Add(0, 0, 0, 0));
    }
}
