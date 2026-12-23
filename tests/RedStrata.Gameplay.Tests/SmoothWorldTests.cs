using System;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Bodies;
using RedStrata.Physics.Character;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Gameplay.Tests;

/// <summary>Smooth land in a game: spawn, pick, players at land that is not loaded, bodies after an edit.</summary>
public static class SmoothWorldTests
{
    private const double Dt = 1 / 60.0;

    /// <summary>Rises by 100/256 m per metre of x.</summary>
    private sealed class Rise(MaterialId soil) : HeightGenerator("test:rise", 1)
    {
        protected override Fixed SurfaceAt(ulong seed, int x, int z) => new((10 * Fixed.UnitsPerMetre) + (Math.Clamp(x, -20, 100) * 100));

        protected override MaterialId BlockAt(ulong seed, int x, int y, int z, int depth) => soil;
    }

    private static GameWorldOptions Options(TestWorld test)
    {
        var blocks = new BlockSet();
        MaterialId soil = blocks.Add("test:soil", 0x5CA840, BlockSet.Cube | MaterialFlags.Layered | MaterialFlags.Smooth);
        return new GameWorldOptions(test.Root, 1, blocks.Registry, new Rise(soil))
        {
            Layout = new WorldLayout(-32, 96),
            ViewRadius = 2,
            FileSystem = test.Files,
        };
    }

    /// <summary>The land between the middles of two columns is a plane here.</summary>
    private static double Top(double x) => 10 + ((x - 0.5) * 100 / 256);

    [Test]
    public static void SpawnPickAndRest()
    {
        using var test = new TestWorld();
        using var world = GameWorld.Open(Options(test));
        Double3 spawn = world.FindSpawn(7, 3);
        Assert.Near(Top(7.5), spawn.Y, 1e-9);
        var player = new Player(world, spawn);
        for (int i = 0; i < 60; i++) player.Step(default, 5, Dt);
        Assert.True(player.OnGround && (player.Feet - spawn).Length < 1e-6, player.Feet.ToString());

        PickHit hit = world.Pick(new Double3(7.75, 20, 3.25), new Double3(0, -1, 0), 50);
        Assert.Near(Top(7.75), hit.Point.Y, 1e-9);
        Assert.Equal(Int3.UnitY, hit.Normal);
        Double3 normal = new Double3(-100 / 256.0, 1, 0).Normalized();
        Assert.True((hit.SurfaceNormal - normal).Length < 1e-12, hit.SurfaceNormal.ToString());

        // A body asleep on the slope wakes when a column that only shares a corner with its own changes.
        PhysicsWorld physics = world.Hosted.Physics;
        BodyHandle body = physics.CreateBody(new BodyDesc { HalfExtents = new Double3(0.2, 0.2, 0.2), Position = spawn + new Double3(0, 0.2, 0), Friction = 0.8 });
        for (int i = 0; i < 200 && !physics.IsSleeping(body); i++) world.Step(spawn);
        Assert.True(physics.IsSleeping(body));
        Assert.True(world.Voxels.TryGetSurface(8, 4, out Fixed top, out MaterialId soil));
        world.Voxels.SetSurface(8, 4, new Fixed(top.Raw - 100), soil);
        world.Step(spawn);
        Assert.False(physics.IsSleeping(body));
        for (int i = 0; i < 100; i++) world.Step(spawn);
        Double3 rest = physics.GetPosition(body);
        Assert.True(rest.Y < spawn.Y + 0.19 && world.Hosted.Collision.TryGround(7, 3, rest.Y, 2, out var ground)
            && Math.Abs(rest.Y - 0.2 - ground.HeightAt(rest.X, rest.Z)) < 1e-4, rest.ToString());
    }

    [Test]
    public static void LandThatIsNotLoadedIsAWallOnASlopeToo()
    {
        var files = new FaultyFileSystem();
        using var test = new TestWorld { Files = files };
        using (var world = GameWorld.Open(Options(test)))
        {
            var cell = new Int3(20, 12, 140); // region (0, 1) begins at z = 128
            world.LoadArea(cell.ToDouble3());
            world.Voxels.Excavate(cell);
        }

        files.UnreadablePart = "r.0.1.";
        using var again = GameWorld.Open(Options(test));
        var player = new Player(again, new Double3(20.5, Top(20.5), 126.5));
        Assert.False(again.IsColumnLoaded(1, 8));
        var toward = new MoveInput(1, 0, Math.PI / 4, false); // +X and +Z
        for (int i = 0; i < 120; i++)
        {
            player.Step(in toward, 4, Dt);
            Assert.True(player.OnGround && Math.Abs(player.Feet.Y - Top(player.Feet.X)) < 1e-5, $"{player.Feet} in step {i}");
        }

        Assert.Near(128 - 0.3, player.Feet.Z, 1e-3, "stopped at the border");
        Assert.Near(20.5 + (8 * Math.Sqrt(0.5)), player.Feet.X, 1e-3, "slid along it, up the slope");
    }
}
