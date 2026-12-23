using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Hosting;
using RedStrata.Storage;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Generation;
using RedStrata.World.Voxels;

namespace RedStrata.Gameplay.Tests;

/// <summary><see cref="GameWorld"/>: editing, spawning, loading, damage and saving.</summary>
public static class WorldTests
{
    private static readonly Double3 Center = new(0.5, Flat.Top, 0.5);
    private static readonly Int3 Ground = new(0, Flat.Top - 1, 0);

    [Test]
    public static void DigAndBuildSurviveAReopen()
    {
        using var test = new TestWorld();
        var built = new Int3(4, Flat.Top, 0);
        using (GameWorld world = test.Open())
        {
            world.LoadArea(Center);
            RaycastHit down = Down(world, 0);
            Assert.True(world.TryDig(in down, out MaterialId removed));
            Assert.Equal(test.Blocks.Stone, removed);
            Assert.False(world.TryDig(in down, out _), "the block is already gone");

            RaycastHit other = Down(world, 4);
            Assert.True(world.TryBuild(in other, test.Blocks.Brick, default));
            Assert.False(world.TryBuild(in other, test.Blocks.Brick, default), "the cell is taken");
            SaveReport report = world.Save();
            Assert.True(report.Ok, report.Error);
            Assert.True(report.Written > 0);
            Assert.Equal(new SaveReport(0, 0, null), world.Save());
        }

        using (GameWorld world = test.Open())
        {
            world.LoadArea(Center);
            Assert.True(world.Voxels.Cell(Ground).Material.IsAir);
            Assert.Equal(test.Blocks.Brick, world.Voxels.Cell(built).Material);
        }
    }

    [Test]
    public static void DisposeSaves()
    {
        using var test = new TestWorld();
        using (GameWorld world = test.Open())
        {
            world.LoadArea(Center);
            RaycastHit down = Down(world, 0);
            Assert.True(world.TryDig(in down, out _));
        }

        using GameWorld reopened = test.Open();
        reopened.LoadArea(Center);
        Assert.True(reopened.Voxels.Cell(Ground).Material.IsAir);
        Assert.Equal(0, test.Log.Lines.Count);
    }

    [Test]
    public static void BuildIsRefusedInTheBodyAndOutsideTheWorld()
    {
        using var test = new TestWorld();
        using GameWorld world = test.Open();
        var player = new Player(world, Center);
        MaterialId brick = test.Blocks.Brick;
        int bottom = world.Voxels.Layout.MinY;

        RaycastHit under = Down(world, 0);
        Assert.False(world.TryBuild(in under, brick, player.Body), "inside the body");
        Assert.True(world.TryBuild(in under, brick, player.Body.Offset(new Double3(3, 0, 0))));

        // Hand-made hits: a digger may stand in a shaft down to the bottom layer.
        Assert.False(world.TryBuild(Hit(new Int3(0, bottom, 0), new Int3(0, -1, 0)), brick, default), "below the layout");
        Assert.False(world.TryBuild(Hit(new Int3(1, bottom, 0), new Int3(-1, 0, 0)), brick, default), "bottom layer");
        Assert.False(world.TryDig(Hit(new Int3(0, bottom, 0), new Int3(0, 1, 0)), out _), "bottom layer");
        Assert.True(world.TryDig(Hit(new Int3(0, bottom + 1, 0), new Int3(0, 1, 0)), out _));
        Assert.False(world.TryBuild(Hit(new Int3(0, world.Voxels.Layout.MaxY - 1, 0), new Int3(0, 1, 0)), brick, default), "above the layout");

        RaycastHit free = Down(world, 5);
        Assert.False(world.TryBuild(in free, MaterialId.Air, default), "air");
        Assert.False(world.TryBuild(in free, new MaterialId(999), default), "unknown block");
        Assert.False(world.TryBuild(Hit(free.Cell, default), brick, default), "no face");
        Assert.False(world.TryBuild(RaycastHit.Miss, brick, default), "miss");
        Assert.False(world.TryDig(RaycastHit.Miss, out _), "miss");
    }

    [Test]
    public static void EditsNeedALoadedRegion()
    {
        using var test = new TestWorld();
        using GameWorld world = test.Open();
        var far = new Int3(5000, Flat.Top - 1, 5000);
        Assert.False(world.CanEdit(far));
        Assert.False(world.IsColumnLoaded(312, 312));
        Assert.False(world.TryDig(Hit(far, new Int3(0, 1, 0)), out _));
        world.LoadArea(far.ToDouble3());
        Assert.True(world.CanEdit(far));
        Assert.True(world.IsColumnLoaded(312, 312));
        Assert.False(world.CanEdit(new Int3(5000, 64, 5000)));
        Assert.False(world.CanEdit(new Int3(5000, -33, 5000)));
    }

    [Test]
    public static void RaycastMissesOnBadInput()
    {
        using var test = new TestWorld();
        using GameWorld world = test.Open();
        Assert.True(Down(world, 0).Hit);
        Assert.False(world.Raycast(new Double3(double.NaN, 0, 0), new Double3(0, -1, 0), 5).Hit);
        Assert.False(world.Raycast(Center, default, 5).Hit);
        Assert.False(world.Raycast(Center, new Double3(0, -1, 0), double.NaN).Hit);
        Assert.False(world.Raycast(Center, new Double3(0, -1, 0), -1).Hit);
        Assert.True(world.Raycast(Center, new Double3(0, -1, 0), double.PositiveInfinity).Hit);
        foreach (double far in new[] { 3e9, 1e18, 1e300 }) // outside the range of block coordinates; must end
        {
            Assert.False(world.Raycast(new Double3(far, 20, 0), new Double3(1, 0, 0), 5).Hit);
            Assert.False(world.Raycast(new Double3(-far, 20, 0), new Double3(-1, 0, 0), 5).Hit);
            Assert.False(world.Raycast(new Double3(0, far, 0), new Double3(0, 1, 0), 5).Hit);
        }

        Assert.False(world.Raycast(Center, new Double3(0, 1, 0), 1e12).Hit, "must end");
        Assert.Throws<ArgumentException>(() => world.FindSpawn(int.MaxValue, 0));
    }

    [Test]
    public static void SpawnStandsOnTheGroundAndSkipsAnEmptyColumn()
    {
        using var test = new TestWorld { Height = (x, _) => x == 1 ? 20 : Flat.Top };
        using GameWorld world = test.Open();
        Assert.Equal(Center, world.FindSpawn(0, 0));
        Assert.True(world.TryDig(Down(world, 0), out _));
        Assert.Equal(Center.WithY(Flat.Top - 1), world.FindSpawn(0, 0));

        for (int y = world.Voxels.Layout.MinY; y < Flat.Top; y++) world.Voxels.Excavate(new Int3(0, y, 0));
        Assert.Equal(new Double3(1.5, 20, 0.5), world.FindSpawn(0, 0));
    }

    [Test]
    public static void SpawnWithoutAnyGroundIsAtTheTop()
    {
        using var test = new TestWorld { Height = (_, _) => -32 };
        using GameWorld world = test.Open();
        Assert.Equal(new Double3(0.5, 64, 0.5), world.FindSpawn(0, 0));
    }

    /// <summary>Ground with a partial top cell: surface at 10.25.</summary>
    private sealed class Fractional(MaterialId stone) : IWorldGenerator, IColumnStage, IMaterialStage
    {
        public GeneratorKey Key => new("test:fractional", 1);
        string IColumnStage.Name => "height";
        string IMaterialStage.Name => "stone";
        public int Radius => 0;
        public string[] Requires => [];
        public void Build(GenerationGraph g) => g.AddColumn(this).AddMaterial(this);

        public void Apply(int x, int z, ref ColumnSample sample, StageContext context) =>
            sample.Surface = new Fixed(10 * Fixed.UnitsPerMetre + Fixed.UnitsPerMetre / 4);

        public bool TryGetMaterial(int x, int y, int z, in ColumnSample sample, StageContext context, out MaterialId material)
        {
            material = stone;
            return true;
        }
    }

    [Test]
    public static void SpawnUsesTheHeightOfAPartialBlock()
    {
        using var test = new TestWorld();
        GameWorldOptions options = test.Options();
        MaterialId soil = test.Blocks.Set.Add("test:soil", 0x855E3D, BlockSet.Cube | MaterialFlags.Layered);
        using GameWorld world = GameWorld.Open(options with { Generator = new Fractional(soil) });
        Double3 spawn = world.FindSpawn(0, 0);
        Assert.Equal(new Double3(0.5, 10.25, 0.5), spawn);

        var player = new Player(world, spawn);
        for (int i = 0; i < 10; i++) player.Step(default, 0, 1.0 / 60);
        Assert.True(player.OnGround);
        Assert.Near(10.25, player.Feet.Y, 1e-6);
    }

    [Test]
    public static void StepLoadsAroundEveryFocus()
    {
        using var test = new TestWorld();
        using GameWorld world = test.Open();
        Double3[] focuses = [new(0, 0, 0), new(3000, 0, 0), new(0, 0, -3000)];
        ulong start = world.Hosted.Simulation.Clock.TickNumber;
        world.Step(ReadOnlySpan<Double3>.Empty);
        Assert.False(world.IsColumnLoaded(0, 0), "no focus loads nothing");
        for (int i = 0; i < 40; i++) world.Step(focuses[1]);
        Assert.False(world.IsColumnLoaded(0, 0));
        Assert.True(world.IsColumnLoaded(187, 0));
        for (int i = 0; i < 40; i++) world.Step(focuses);
        Assert.True(world.IsColumnLoaded(0, 0));
        Assert.True(world.IsColumnLoaded(0, -188));
        Assert.Equal(start + 81, world.Hosted.Simulation.Clock.TickNumber);
        Assert.Throws<ArgumentException>(() => world.Step(new Double3(double.NaN, 0, 0)));
    }

    [Test]
    public static void ViewRadiusSizesLoadingAndTheTerrainCache()
    {
        using var test = new TestWorld();
        using GameWorld world = GameWorld.Open(test.Options() with { ViewRadius = 20 });
        for (int i = 0; i < 60; i++) world.Step(Center);
        for (int c = -24; c <= 24; c += 4)
        {
            Assert.True(world.IsColumnLoaded(c, 24) && world.IsColumnLoaded(-24, c), "column " + c);
        }

        Assert.Equal(49 * 49 * 5 / 4, world.Voxels.Terrain!.Capacity);
        Assert.Throws<ArgumentOutOfRangeException>(() => GameWorld.Open(test.Options() with { ViewRadius = 33 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => GameWorld.Open(test.Options() with { ViewRadius = 1 }));
    }

    [Test]
    public static void DamagedRegionShowsTerrainAndIsNeverWritten()
    {
        using var test = new TestWorld();
        using (GameWorld world = test.Open())
        {
            world.LoadArea(Center);
            Assert.True(world.TryDig(Down(world, 0), out _));
        }

        string file = test.RegionFile(0, 0);
        byte[] bytes = File.ReadAllBytes(file);
        bytes[^3] ^= 0xFF;
        File.WriteAllBytes(file, bytes);

        using (GameWorld world = test.Open())
        {
            var player = new Player(world, Center);
            for (int i = 0; i < 30; i++)
            {
                world.Step(player.Feet);
                player.Step(default, 4, 1.0 / 60);
            }

            world.LoadArea(Center);
            Assert.True(world.DamagedRegions.Contains(new RegionPos(0, 0)));
            Assert.Equal(1, world.DamagedRegions.Count);
            Assert.True(world.IsColumnLoaded(0, 0), "it is shown");
            Assert.Equal(test.Blocks.Stone, world.Voxels.Cell(Ground).Material);
            Assert.True(player.OnGround, "it can be walked on");
            Assert.False(world.CanEdit(Ground));
            Assert.False(world.TryDig(Down(world, 0), out _));
            Assert.False(world.TryBuild(Down(world, 0), test.Blocks.Brick, default));

            // Another region is saved as usual.
            Assert.True(world.TryDig(Down(world, -3), out _));
            SaveReport report = world.Save();
            Assert.True(report.Ok, report.Error);

            // A direct write is lost, but neither fails the save nor touches the file.
            world.Voxels.Excavate(Ground);
            world.Step(Center);
            Assert.True(world.Save().Ok);
        }

        Assert.SequenceEqual(bytes, File.ReadAllBytes(file));
        Assert.Equal(1, test.Log.Count("damaged"));
        Assert.Equal(1, test.Log.Lines.Count);
    }

    [Test]
    public static void UnreadableRegionStaysClosedUntilARetryWorks()
    {
        var files = new FaultyFileSystem();
        using var test = new TestWorld { Files = files };
        using (GameWorld world = test.Open())
        {
            world.LoadArea(Center);
            Assert.True(world.TryDig(Down(world, 0), out _));
        }

        using GameWorld reopened = test.Open();
        files.UnreadablePart = "r.0.0.";
        reopened.LoadArea(Center);
        Assert.False(reopened.IsColumnLoaded(0, 0));
        Assert.True(reopened.IsColumnLoaded(-1, 0));
        Assert.False(reopened.CanEdit(Ground));
        Assert.Equal(0, reopened.DamagedRegions.Count);
        Assert.Equal(1, test.Log.Count("cannot be read right now"));

        files.UnreadablePart = null;
        for (int i = 0; i < 200 && !reopened.IsColumnLoaded(0, 0); i++) reopened.Step(Center);
        Assert.True(reopened.CanEdit(Ground));
        Assert.True(reopened.Voxels.Cell(Ground).Material.IsAir, "the saved edit is back");
    }

    [Test]
    public static void EditsOfAnUnreadableRegionAreReportedAndSavedOnceItReads()
    {
        var files = new FaultyFileSystem();
        using var test = new TestWorld { Files = files };
        using (GameWorld world = test.Open())
        {
            world.LoadArea(Center);
            Assert.True(world.TryDig(Down(world, 0), out _));
        }

        var direct = new Int3(5, 30, 5);
        files.UnreadablePart = "r.0.0.";
        using (GameWorld world = test.Open())
        {
            world.Voxels.Fill(direct, test.Blocks.Brick);
            for (int i = 0; i < 500; i++) world.Step(Center); // the retry pause is now at its longest
            SaveReport report = world.Save();
            Assert.False(report.Ok);
            Assert.Equal(1, report.Unsaved);
            Assert.NotNull(report.Error);
            files.UnreadablePart = null;
        }

        using GameWorld reopened = test.Open();
        reopened.LoadArea(Center);
        Assert.Equal(test.Blocks.Brick, reopened.Voxels.Cell(direct).Material);
        Assert.True(reopened.Voxels.Cell(Ground).Material.IsAir, "the older edit is kept");
    }

    [Test]
    public static void SaveReportsAStorageFailureAndDisposeReleasesTheLock()
    {
        foreach (Exception error in new Exception[] { new IOException("test: disk full"), new UnauthorizedAccessException("test: read only") })
        {
            var files = new FaultyFileSystem();
            using var test = new TestWorld { Files = files };
            using (GameWorld world = test.Open())
            {
                world.LoadArea(Center);
                Assert.True(world.TryDig(Down(world, 0), out _));
                files.WriteError = error;
                SaveReport report = world.Save();
                Assert.False(report.Ok);
                Assert.Equal(0, report.Written);
                Assert.True(report.Unsaved > 0);
                Assert.True(report.Error!.Contains("test:", StringComparison.Ordinal), report.Error);

                files.WriteError = null;
                Assert.True(world.Save().Ok, "a later save writes everything");

                Assert.True(world.TryDig(Down(world, 2), out _));
                files.WriteError = error;
            }

            Assert.True(test.Log.Count("not saved") == 1, string.Join('\n', test.Log.Lines));
            files.WriteError = null;
            using GameWorld reopened = test.Open(); // throws if the lock is still held
            reopened.LoadArea(Center);
            Assert.True(reopened.Voxels.Cell(Ground).Material.IsAir);
            Assert.False(reopened.Voxels.Cell(new Int3(2, Flat.Top - 1, 0)).Material.IsAir);
        }
    }

    [Test]
    public static void CodecsNeedRegionOf()
    {
        using var test = new TestWorld();
        Assert.Throws<ArgumentException>(() => GameWorld.Open(test.Options() with { Codecs = new ComponentCodecRegistry() }));
        using GameWorld world = GameWorld.Open(test.Options() with { Codecs = new ComponentCodecRegistry(), RegionOf = (_, _) => default });
        Assert.False(world.Hosted.IdentityPending);
    }

    /// <summary>The game's own delegate throws inside the save. The error is reported, and the workers and the lock still go.</summary>
    [Test]
    public static void DisposeReleasesEverythingWhenTheGameBreaksTheSave()
    {
        using var test = new TestWorld();
        GameWorldOptions options = test.Options() with
        {
            Codecs = new ComponentCodecRegistry(),
            RegionOf = (_, _) => throw new InvalidOperationException("test: no position"),
        };
        GameWorld world = GameWorld.Open(options);
        world.Hosted.Entities.Add(world.Hosted.Entities.Create(), new PersistentId(1));
        SaveReport report = world.Save();
        Assert.Equal(1, report.Unsaved);
        Assert.True(report.Error!.Contains("the region of an entity", StringComparison.Ordinal), report.Error);
        world.Dispose();
        Assert.Throws<ObjectDisposedException>(() => world.Jobs.Schedule(static () => { }));
        using GameWorld again = test.Open();
    }

    [Test]
    public static void AttachedWorldLeavesTheHostAlone()
    {
        using var test = new TestWorld();
        using var host = new HostedWorld(test.Options().ToHostedOptions());
        GameWorld world = GameWorld.Attach(host);
        Assert.True(world.IsAttached);
        Assert.True(ReferenceEquals(host, world.Hosted));
        Assert.Null(world.Voxels.Terrain);
        Assert.Throws<InvalidOperationException>(() => world.Step(Center));
        Assert.Throws<InvalidOperationException>(() => world.Step(ReadOnlySpan<Double3>.Empty));
        Assert.Throws<InvalidOperationException>(() => world.Save());
        Assert.Throws<InvalidOperationException>(() => world.Jobs.TryRunOne());

        world.Dispose();
        host.SetFocus([Center]);
        host.Tick();
        world.LoadArea(Center);
        Assert.True(world.TryDig(Down(world, 0), out _));
        host.SaveAll();
        Assert.Equal(0, host.UnsavedRegionCount);
    }

    [Test]
    public static void GameplayDoesNotReferenceTheClientSide()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var open = new Stack<Assembly>([typeof(GameWorld).Assembly]);
        while (open.TryPop(out Assembly? assembly))
        {
            foreach (AssemblyName name in assembly.GetReferencedAssemblies())
            {
                if (name.Name!.StartsWith("RedStrata.", StringComparison.Ordinal) && seen.Add(name.Name)) open.Push(Assembly.Load(name));
            }
        }

        Assert.True(seen.Contains("RedStrata.Hosting"));
        foreach (string name in seen)
        {
            foreach (string part in new[] { "App", "View", "Platform", "Render" })
            {
                Assert.False(name.StartsWith("RedStrata." + part, StringComparison.Ordinal), name);
            }
        }
    }

    private static RaycastHit Down(GameWorld world, int x) =>
        world.Raycast(new Double3(x + 0.5, Flat.Top + 3, 0.5), new Double3(0, -1, 0), 100);

    private static RaycastHit Hit(Int3 cell, Int3 normal) => new(true, cell, normal, default, 1, default);
}
