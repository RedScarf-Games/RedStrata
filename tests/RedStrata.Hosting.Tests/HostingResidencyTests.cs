using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Hosting;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Generation;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting.Tests;

/// <summary>Residency-driven load, eviction and writeback through <see cref="HostedWorld"/>.</summary>
public static class HostingResidencyTests
{
    private static string NewRoot()
    {
        return Path.Combine(Path.GetTempPath(), "rs-residency-" + Guid.NewGuid().ToString("N"));
    }

    [Test]
    public static void EditsSurviveFocusMovingAway()
    {
        string root = NewRoot();
        try
        {
            var materials = new MaterialRegistry();
            materials.RegisterBlockState("test:stone", materials.RegisterMaterial("test:stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision));
            materials.Freeze();
            var options = new HostedWorldOptions(root, new HostEmptyGenerator(), 7, WorldLayout.Standard, materials);
            var cell = new Int3(1, 5, 1);
            using var world = new HostedWorld(options);
            world.SetFocus(new List<Double3> { new Double3(1, 5, 1) });
            world.Tick();
            world.Voxels.SetBlock(cell, new BlockStateId(1));
            world.SetFocus(new List<Double3> { new Double3(100000, 0, 100000) });
            for (int i = 0; i < 10; i++)
            {
                world.Tick();
            }

            world.SetFocus(new List<Double3> { new Double3(1, 5, 1) });
            for (int i = 0; i < 10; i++)
            {
                world.Tick();
            }

            Assert.True(world.Voxels.HasDelta(WorldLayout.ChunkOf(cell)), "edit lost after eviction and reload");
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Test]
    public static void EditsInAnyRegionSurviveSaveAndReopen()
    {
        string root = NewRoot();
        try
        {
            MaterialRegistry materials = StoneMaterials();
            var options = new HostedWorldOptions(root, new HostEmptyGenerator(), 7, WorldLayout.Standard, materials);
            // Negative coordinates, a region border on both sides, and a distant region.
            Int3[] cells =
            {
                new Int3(-1, 5, -1),
                new Int3(0, 5, 0),
                new Int3(1, 5, 1),
                new Int3(-300, 5, -300),
            };
            using (var world = new HostedWorld(options))
            {
                foreach (Int3 cell in cells)
                {
                    world.SetFocus(new List<Double3> { new Double3(cell.X, cell.Y, cell.Z) });
                    LoadAround(world);
                    world.Voxels.SetBlock(cell, new BlockStateId(1));
                }

                // Move away so every edited region is released through writeback.
                world.SetFocus(new List<Double3> { new Double3(100000, 0, 100000) });
                LoadAround(world);
            }

            using (var reopened = new HostedWorld(options))
            {
                foreach (Int3 cell in cells)
                {
                    reopened.SetFocus(new List<Double3> { new Double3(cell.X, cell.Y, cell.Z) });
                    LoadAround(reopened);
                    Assert.True(reopened.Voxels.HasDelta(WorldLayout.ChunkOf(cell)), "edit lost across save and reopen");
                }
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static MaterialRegistry StoneMaterials()
    {
        var materials = new MaterialRegistry();
        materials.RegisterBlockState("test:stone", materials.RegisterMaterial("test:stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision));
        materials.Freeze();
        return materials;
    }

    private static void LoadAround(HostedWorld world)
    {
        for (int i = 0; i < 10; i++)
        {
            world.Tick();
        }
    }

    private static void DeleteRoot(string root)
    {
        try
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}
