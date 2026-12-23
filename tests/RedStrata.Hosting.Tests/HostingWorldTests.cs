using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.Hosting;
using RedStrata.World;
using RedStrata.World.Generation;


namespace RedStrata.Hosting.Tests;

/// <summary>Empty generator: the world is defined only by explicit edits.</summary>
internal sealed class HostEmptyGenerator : IWorldGenerator
{
    private readonly string _name;
    private readonly int _version;

    public HostEmptyGenerator(string name = "test.hosting.world", int version = 1)
    {
        _name = name;
        _version = version;
    }

    public GeneratorKey Key => new GeneratorKey(_name, _version);

    public void Build(GenerationGraph g)
    {
        g.AddMaterial(new AirStage());
    }

    /// <summary>Material stage that leaves every cell as air.</summary>
    private sealed class AirStage : IMaterialStage
    {
        public string Name => "test.hosting.air";

        public int Radius => 0;

        public bool TryGetMaterial(int x, int y, int z, in ColumnSample sample, StageContext context, out MaterialId material)
        {
            material = MaterialId.Air;
            return false;
        }
    }
}

/// <summary>Composition and persistence of <see cref="HostedWorld"/>.</summary>
public static class HostingWorldTests
{
    private static string NewRoot()
    {
        return Path.Combine(Path.GetTempPath(), "rs-hosting-" + Guid.NewGuid().ToString("N"));
    }

    private static HostedWorldOptions Options(string root, ulong seed = 42, HostEmptyGenerator? gen = null)
    {
        var materials = new MaterialRegistry();
        materials.RegisterBlockState("test:stone", materials.RegisterMaterial("test:stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision));
        materials.Freeze();
        return new HostedWorldOptions(root, gen ?? new HostEmptyGenerator(), seed, WorldLayout.Standard, materials);
    }

    private static void Cleanup(string root)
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

    [Test]
    public static void SaveThenReopenKeepsEdits()
    {
        string root = NewRoot();
        try
        {
            var cell = new Int3(3, 10, 4);
            using (var first = new HostedWorld(Options(root)))
            {
                first.Voxels.SetBlock(cell, new BlockStateId(1));
                first.SaveAll();
            }

            using var second = new HostedWorld(Options(root));
            second.SetFocus(new List<Double3> { new Double3(cell.X, cell.Y, cell.Z) });
            for (int t = 0; t < 10 && !second.Voxels.HasDelta(WorldLayout.ChunkOf(cell)); t++)
            {
                second.Tick();
            }
            Assert.True(second.Voxels.HasDelta(WorldLayout.ChunkOf(cell)), "edited chunk not restored");
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Test]
    public static void SeedMismatchThrows()
    {
        string root = NewRoot();
        try
        {
            using (var first = new HostedWorld(Options(root, seed: 1)))
            {
                first.SaveAll();
            }

            Assert.Throws<InvalidOperationException>(() => new HostedWorld(Options(root, seed: 2)).Dispose());
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Test]
    public static void GeneratorKeyMismatchThrows()
    {
        string root = NewRoot();
        try
        {
            using (var first = new HostedWorld(Options(root)))
            {
                first.SaveAll();
            }

            var other = new HostEmptyGenerator("test.hosting.other", 1);
            Assert.Throws<InvalidOperationException>(() => new HostedWorld(Options(root, gen: other)).Dispose());
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Test]
    public static void TickRunsWithFocusWithoutThrowing()
    {
        string root = NewRoot();
        try
        {
            using var world = new HostedWorld(Options(root));
            world.SetFocus(new List<Double3> { new Double3(0, 0, 0) });
            for (int i = 0; i < 5; i++)
            {
                world.Tick();
            }

            Assert.Equal(0, world.PendingWriteback);
        }
        finally
        {
            Cleanup(root);
        }
    }
}
