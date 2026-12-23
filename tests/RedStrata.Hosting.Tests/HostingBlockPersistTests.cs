using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Generation;

namespace RedStrata.Hosting.Tests;

/// <summary>Block edits survive SaveAll and reopen, with and without a viewer focus.</summary>
public sealed class HostingBlockPersistTests
{
    private static string NewRoot() => Path.Combine(Path.GetTempPath(), "rs-block-" + Guid.NewGuid().ToString("N"));

    private static HostedWorldOptions Options(string root, out BlockStateId stone)
    {
        var materials = new MaterialRegistry();
        var mat = materials.RegisterMaterial("test:stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
        stone = materials.RegisterBlockState("test:stone", mat);
        materials.Freeze();
        return new HostedWorldOptions(root, new HostEmptyGenerator(), 7, WorldLayout.Standard, materials);
    }

    [Test]
    public void BlockSurvivesSaveAllWithoutFocus()
    {
        RunCase(focus: false);
    }

    [Test]
    public void BlockSurvivesSaveAllWithFocus()
    {
        RunCase(focus: true);
    }

    private static void RunCase(bool focus)
    {
        string root = NewRoot();
        var cell = new Int3(8, 9, 8);
        BlockStateId stone;
        using (var hw = new HostedWorld(Options(root, out stone)))
        {
            if (focus)
            {
                hw.SetFocus(new List<Double3> { new Double3(cell.X, cell.Y, cell.Z) });
                for (int i = 0; i < 10; i++) hw.Tick();
            }

            hw.Voxels.SetBlock(cell, stone);
            Assert.True(hw.Voxels.Cell(cell).Block == stone, "not set before save");
            hw.SaveAll();
            Assert.True(hw.Voxels.Cell(cell).Block == stone, "block lost in memory after SaveAll");
        }

        using (var hw = new HostedWorld(Options(root, out stone)))
        {
            Assert.True(hw.EnsureLoaded(cell), "region could not be loaded after reopen");
            Assert.True(hw.Voxels.Cell(cell).Block == stone, "block lost after reopen");
        }
    }
}
