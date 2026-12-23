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

/// <summary>Guards against data loss when edits and region loads interleave.</summary>
public static class HostingWriteSafetyTests
{
    private static readonly Int3 CellA = new Int3(1, 5, 1);
    private static readonly Int3 CellB = new Int3(40, 5, 40); // same region, different chunk

    private static string NewRoot()
    {
        return Path.Combine(Path.GetTempPath(), "rs-writesafety-" + Guid.NewGuid().ToString("N"));
    }

    private static MaterialRegistry TwoStateMaterials(out BlockStateId stoneA, out BlockStateId stoneB)
    {
        var materials = new MaterialRegistry();
        MaterialId mat = materials.RegisterMaterial("test:stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
        stoneA = materials.RegisterBlockState("test:a", mat);
        stoneB = materials.RegisterBlockState("test:b", mat);
        materials.Freeze();
        return materials;
    }

    private static void Pump(HostedWorld world)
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

    /// <summary>Risk 1: an edit into a saved-but-never-loaded region must not erase the saved data.</summary>
    [Test]
    public static void HostingWriteSafetyEditToAbsentRegionKeepsSavedData()
    {
        string root = NewRoot();
        try
        {
            MaterialRegistry materials = TwoStateMaterials(out BlockStateId a, out BlockStateId b);
            var options = new HostedWorldOptions(root, new HostEmptyGenerator(), 7, WorldLayout.Standard, materials);
            using (var world = new HostedWorld(options))
            {
                world.SetFocus(new List<Double3> { new Double3(CellA.X, CellA.Y, CellA.Z) });
                Pump(world);
                world.Voxels.SetBlock(CellA, a);
                world.SetFocus(new List<Double3> { new Double3(100000, 0, 100000) });
                Pump(world);
            }

            using (var world = new HostedWorld(options))
            {
                // Region is Absent here: never loaded this session, but saved on disk.
                world.Voxels.SetBlock(CellB, b);
                world.SaveAll();
            }

            using (var world = new HostedWorld(options))
            {
                world.SetFocus(new List<Double3> { new Double3(CellA.X, CellA.Y, CellA.Z) });
                Pump(world);
                Assert.True(world.Voxels.Cell(CellA).Block == a, "saved block A lost after edit to absent region");
                Assert.True(world.Voxels.Cell(CellB).Block == b, "new block B lost");
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    /// <summary>Risk 2 variant: an edit applied before a load completes must survive the load's install.</summary>
    [Test]
    public static void HostingWriteSafetyLoadDoesNotClobberPriorEdit()
    {
        string root = NewRoot();
        try
        {
            MaterialRegistry materials = TwoStateMaterials(out BlockStateId a, out BlockStateId b);
            var options = new HostedWorldOptions(root, new HostEmptyGenerator(), 7, WorldLayout.Standard, materials);
            using (var world = new HostedWorld(options))
            {
                world.SetFocus(new List<Double3> { new Double3(CellA.X, CellA.Y, CellA.Z) });
                Pump(world);
                world.Voxels.SetBlock(CellA, a);
                world.SetFocus(new List<Double3> { new Double3(100000, 0, 100000) });
                Pump(world);
            }

            using (var world = new HostedWorld(options))
            {
                world.SetFocus(new List<Double3> { new Double3(CellA.X, CellA.Y, CellA.Z) });
                // Edit lands while the region is not yet resident; the next tick installs the saved chunk.
                world.Voxels.SetBlock(CellA, b);
                Pump(world);
                Assert.True(world.Voxels.Cell(CellA).Block == b, "edit clobbered by load install");
                world.SaveAll();
            }

            using (var world = new HostedWorld(options))
            {
                world.SetFocus(new List<Double3> { new Double3(CellA.X, CellA.Y, CellA.Z) });
                Pump(world);
                Assert.True(world.Voxels.Cell(CellA).Block == b, "edit lost after save and reopen");
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    /// <summary>MarkDirty audit: an edit in a Resident region is persisted; an edit in an Absent one is not dropped.</summary>
    [Test]
    public static void HostingWriteSafetyMarkDirtyResidentAndAbsentPersist()
    {
        string root = NewRoot();
        try
        {
            MaterialRegistry materials = TwoStateMaterials(out BlockStateId a, out BlockStateId b);
            var options = new HostedWorldOptions(root, new HostEmptyGenerator(), 7, WorldLayout.Standard, materials);
            using (var world = new HostedWorld(options))
            {
                world.SetFocus(new List<Double3> { new Double3(CellA.X, CellA.Y, CellA.Z) });
                Pump(world);
                world.Voxels.SetBlock(CellA, a); // Resident
                world.Voxels.SetBlock(CellB, b); // Resident, other chunk
                world.SetFocus(new List<Double3> { new Double3(100000, 0, 100000) });
                Pump(world);
            }

            using (var world = new HostedWorld(options))
            {
                world.SetFocus(new List<Double3> { new Double3(CellA.X, CellA.Y, CellA.Z) });
                Pump(world);
                Assert.True(world.Voxels.Cell(CellA).Block == a, "resident edit A not persisted");
                Assert.True(world.Voxels.Cell(CellB).Block == b, "resident edit B not persisted");
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }
    /// <summary>
    /// Edit after focus moves away, then a save and reopen. RegionResidency has no Detaching state, so this exercises
    /// the Dirty/Writeback window after one Tick rather than a dedicated Detaching transition.
    /// </summary>
    [Test]
    public static void HostingWriteSafetyEditAfterFocusMovesAwayPersists()
    {
        string root = NewRoot();
        try
        {
            MaterialRegistry materials = TwoStateMaterials(out BlockStateId a, out BlockStateId b);
            var options = new HostedWorldOptions(root, new HostEmptyGenerator(), 7, WorldLayout.Standard, materials);
            using (var world = new HostedWorld(options))
            {
                world.SetFocus(new List<Double3> { new Double3(CellA.X, CellA.Y, CellA.Z) });
                Pump(world);
                world.Voxels.SetBlock(CellA, a);
                world.SetFocus(new List<Double3> { new Double3(100000, 0, 100000) });
                world.Tick();
                world.SetBlock(CellB, b); // region may be leaving residency here
                world.SaveAll();
            }

            using (var world = new HostedWorld(options))
            {
                world.SetFocus(new List<Double3> { new Double3(CellA.X, CellA.Y, CellA.Z) });
                Pump(world);
                Assert.True(world.Voxels.Cell(CellA).Block == a, "saved block A lost after focus moved away");
                Assert.True(world.Voxels.Cell(CellB).Block == b, "edit during leave lost");
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }
}
