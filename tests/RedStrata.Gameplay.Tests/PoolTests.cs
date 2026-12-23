using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Bodies;
using RedStrata.Physics.Character;
using RedStrata.Testing;
using RedStrata.World;

namespace RedStrata.Gameplay.Tests;

/// <summary>Everything that moves treats a cell of a fluid material like a cell with the same fluid in its fluid layer.</summary>
public static class PoolTests
{
    private const double Dt = 1.0 / 60;
    private const int Depth = 5;
    private static readonly Double3 Start = new(0.5, Flat.Top - 4, 0.5);

    private static readonly MoveInput Ahead = new(1, 0, 0, false);

    private enum Pool { FluidLayer, Terrain, Block }

    [Test]
    public static void APlayerSwimsInEveryKindOfPool()
    {
        SameInEveryPool(static world =>
        {
            var path = new List<Double3>();
            var player = new Player(world, Start);
            for (int i = 0; i < 90; i++)
            {
                player.Step(new MoveInput(0, 0, 0, true), 4, Dt);
                path.Add(player.Feet);
            }

            Assert.True(player.Feet.Y > Start.Y + 2, "jump swims up, feet at " + player.Feet.Y);
            for (int i = 0; i < 90; i++)
            {
                player.Step(in Ahead, 4, Dt);
                path.Add(player.Feet);
            }

            Assert.True(Math.Abs(player.Feet.Z - Start.Z) > 1, "the fluid is no wall");
            return path;
        });
    }

    [Test]
    public static void APlayerDivesInEveryKindOfPool()
    {
        SameInEveryPool(static world =>
        {
            const double floor = Flat.Top - Depth;
            var path = new List<Double3>();
            var player = new Player(world, Start.WithY(Flat.Top - 1));
            Swim(default, 60);
            double rest = player.Feet.Y;
            Swim(default, 60);
            Assert.Near(rest, player.Feet.Y, 1e-6, "floats without keys");

            Swim(new MoveInput(0, 0, 0, false) { Down = true }, 60);
            Assert.InRange(player.Feet.Y, rest - 2.5, rest - 1.5, "SwimSpeed limits the way of one second");
            Swim(new MoveInput(0, 0, 0, true) { Down = true }, 60);
            double middle = player.Feet.Y;
            Swim(new MoveInput(0, 0, 0, true) { Down = true }, 60);
            Assert.Near(middle, player.Feet.Y, 1e-3, "both keys cancel out");

            Swim(new MoveInput(0, 0, 0, false) { Down = true }, 300);
            Assert.Near(floor, player.Feet.Y, 1e-6, "stands on the floor");
            Assert.True(player.InFluid);

            Swim(new MoveInput(0, 0, 0, true), 240);
            Assert.True(player.Feet.Y > Flat.Top - 1.5, "came back up, feet at " + player.Feet.Y);
            Swim(new MoveInput(1, 0, 0, true), 480);
            Assert.True(player.Feet.Z > 9 && player.Feet.Y >= Flat.Top - 1e-3, "left the pool, feet at " + player.Feet);
            return path;

            void Swim(MoveInput input, int steps)
            {
                for (int i = 0; i < steps; i++)
                {
                    player.Step(in input, 4, Dt);
                    path.Add(player.Feet);
                    Assert.True(player.Feet.Y >= floor - 1e-9, "never through the floor");
                }
            }
        });
    }

    [Test]
    public static void DownSinksInFlightAndDoesNothingOnLand()
    {
        using var test = new TestWorld { Height = (x, z) => Flat.Top + (z > 4 ? 1 : 0) };
        using GameWorld world = test.Open();
        var ground = new Double3(0.5, Flat.Top, 0.5);
        world.LoadArea(ground);
        var with = new Player(world, ground);
        var without = new Player(world, ground);
        for (int i = 0; i < 300; i++)
        {
            var input = new MoveInput(1, 0, i / 60.0, i % 40 < 3);
            with.Step(input with { Down = true }, 4, Dt);
            without.Step(in input, 4, Dt);
            Assert.Equal(without.Feet, with.Feet);
            Assert.Equal(without.Velocity, with.Velocity);
        }

        with.Teleport(ground + new Double3(0, 5, 0));
        with.Mode = CharacterMode.Flying;
        with.Step(new MoveInput(0, 0, 0, true) { Down = true }, 4, Dt);
        Assert.Near(Flat.Top + 5, with.Feet.Y, 1e-9);
        for (int i = 0; i < 60; i++) with.Step(new MoveInput(0, 0, 0, false) { Down = true }, 4, Dt);
        Assert.Near(Flat.Top + 1, with.Feet.Y, 1e-6);
        for (int i = 0; i < 60; i++) with.Step(new MoveInput(0, 0, 0, false) { Down = true }, 4, Dt);
        Assert.Near(Flat.Top, with.Feet.Y, 1e-6, "stops at the ground");
    }

    [Test]
    public static void ABodyFloatsInEveryKindOfPool()
    {
        SameInEveryPool(static world =>
        {
            var path = new List<Double3>();
            BodyMover mover = world.CreateMover(new BodySettings(0.25, 0.5));
            var body = new BodyState { Feet = Start };
            for (int i = 0; i < 600; i++)
            {
                mover.Step(ref body, Dt);
                path.Add(body.Feet);
                if (i == 60) Assert.True(body.InFluid && body.Velocity.Y > 0.5, "rises");
            }

            Assert.InRange(body.Feet.Y, Flat.Top - 0.6, Flat.Top, "floats at the surface");
            return path;
        });
    }

    [Test]
    public static void ARigidBodyIsCarriedInEveryKindOfPool()
    {
        SameInEveryPool(static world =>
        {
            var path = new List<Double3>();
            BodyHandle wood = world.Hosted.Physics.CreateBody(new BodyDesc
            {
                Position = Start,
                HalfExtents = new Double3(0.25, 0.25, 0.25),
                Mass = 0.125 * 400, // 400 kg/m3
            });
            for (int i = 0; i < 900; i++)
            {
                world.Step(Start);
                path.Add(world.Hosted.Physics.GetPosition(wood));
            }

            // Two fifths of it are under the surface, which lies several cells above the start.
            Assert.Near(Flat.Top + 0.05, path[^1].Y, 0.03, "floats at the surface");
            return path;
        });
    }

    /// <summary>Runs in a pool of each kind and expects the same path to the last bit.</summary>
    private static void SameInEveryPool(Func<GameWorld, List<Double3>> run)
    {
        List<Double3> expected = [];
        foreach (Pool pool in Enum.GetValues<Pool>())
        {
            using var test = new TestWorld();
            GameWorldOptions options = test.Options();
            MaterialId water = test.Blocks.Set.Add("water", 0x3060C0, MaterialFlags.Fluid);
            BlockStateId block = test.Blocks.Set.Registry.RegisterBlockState("water", water);
            using GameWorld world = GameWorld.Open(options);
            world.LoadArea(Start);
            for (int x = -3; x <= 3; x++)
            {
                for (int z = -8; z <= 8; z++)
                {
                    for (int y = Flat.Top - Depth; y < Flat.Top; y++)
                    {
                        var cell = new Int3(x, y, z);
                        world.Voxels.SetSpan(cell, pool == Pool.Terrain ? water : MaterialId.Air, pool == Pool.FluidLayer ? water : MaterialId.Air);
                        if (pool == Pool.Block) world.Voxels.SetBlock(cell, block);
                    }
                }
            }

            List<Double3> path = run(world);
            if (pool == Pool.FluidLayer) expected = path;
            Assert.Equal(expected.Count, path.Count);
            for (int i = 0; i < path.Count; i++) Assert.Equal(expected[i], path[i], pool + " step " + i);
        }
    }
}
