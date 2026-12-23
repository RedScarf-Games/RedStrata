using RedStrata.Core.Mathematics;
using RedStrata.Meshing;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace Delve.Game.Tests;

public static class RemeshTests
{
    [Test]
    public static void DiggingChangesTheSectionMesh()
    {
        using DelveGame g = TestWorld.Open(3);
        TestWorld.Idle(g, 0.5, 0, -1.5);
        var mesher = new SectionMesher(g.World.Voxels, WorldLayout.Standard,
            (in CellInfo c) => c.Material.IsAir ? VoxelAppearance.Invisible : new VoxelAppearance(VoxelRenderMode.Opaque, 1, 1, 1));
        Int3 cell = g.Target.Cell;
        Assert.True(g.Target.Valid, "target");
        int cx = cell.X >> 4, sy = cell.Y >> 4, cz = cell.Z >> 4;
        var before = new MeshBuffer();
        mesher.Build(cx, sy, cz, before);
        int b = before.OpaqueVertexCount;
        bool changed = false;
        g.World.Voxels.CellEdited += _ => changed = true;
        Assert.True(g.TryDig(), "dig");
        Assert.True(changed, "CellEdited raised");
        Assert.True(g.World.Voxels.Cell(cell).Material.IsAir, "cell is air after dig");
        var after = new MeshBuffer();
        mesher.Build(cx, sy, cz, after);
        Assert.True(after.OpaqueVertexCount != b, "mesh changed: before " + b + " after " + after.OpaqueVertexCount);
    }
}

public static class ResidencyAfterEditTests
{
    [Test]
    public static void SectionStaysReadyAfterDigging()
    {
        using DelveGame g = TestWorld.Open(3);
        TestWorld.Idle(g, 0.5, 0, -1.5);
        Int3 cell = g.Target.Cell;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!g.Columns.IsReady(cell.X >> 4, cell.Z >> 4) && sw.Elapsed.TotalSeconds < 10)
        {
            g.Update(DelveGame.Step, TestWorld.Idle(0, -1.5));
            System.Threading.Thread.Sleep(1);
        }
        Assert.True(g.Columns.IsReady(cell.X >> 4, cell.Z >> 4), "ready before");
        Assert.True(g.TryDig(), "dig");
        Assert.True(g.Columns.IsReady(cell.X >> 4, cell.Z >> 4), "ready after edit (Dirty is still loaded)");
    }
}
