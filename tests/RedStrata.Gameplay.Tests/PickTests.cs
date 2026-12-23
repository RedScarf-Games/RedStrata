using System;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Character;
using RedStrata.Testing;
using RedStrata.World.Voxels;

namespace RedStrata.Gameplay.Tests;

/// <summary><see cref="GameWorld.Pick"/> and the objects of <see cref="Hosting.HostedWorld.Solids"/> in a game.</summary>
public static class PickTests
{
    private static readonly Double3 Eye = new(4.5, 20, 4.5);
    private static readonly Double3 Down = new(0, -2, 0);

    [Test]
    public static void PickReturnsTheNearerOfLandAndObjects()
    {
        using var test = new TestWorld();
        using GameWorld world = test.Open();
        world.LoadArea(Eye);
        PickHit land = world.Pick(Eye, Down, 50);
        Assert.True(land.Hit && !land.IsSolid && land.Land == world.Raycast(Eye, Down, 50));
        Assert.Equal(new Double3(4.5, Flat.Top, 4.5), land.Point);
        Assert.Equal(Int3.UnitY, land.Normal);
        Assert.Equal(10.0, land.Distance);
        Assert.False(world.Pick(Eye, Down, 9).Hit);

        int house = world.Hosted.Solids.Add([new Aabb(new Double3(3, 9, 3), new Double3(6, 12.5, 6))], 77);
        PickHit roof = world.Pick(Eye, Down, 50);
        Assert.True(roof.Hit && roof.IsSolid && !roof.Land.Hit);
        Assert.Equal((house, 77L), (roof.Solid.Id, roof.Solid.Tag));
        Assert.Equal((new Double3(4.5, 12.5, 4.5), Int3.UnitY, 7.5), (roof.Point, roof.Normal, roof.Distance));
        Assert.Equal(land.Land, world.Raycast(Eye, Down, 50)); // land only, as before
        Assert.False(world.Pick(Eye, Down, 7).Hit);

        // Behind land it is not seen, and at the same height as the land it comes first.
        Assert.True(world.Hosted.Solids.Remove(house));
        int cellar = world.Hosted.Solids.Add([new Aabb(new Double3(3, 2, 3), new Double3(6, 9, 6))], 0);
        Assert.False(world.Pick(Eye, Down, 50).IsSolid);
        Assert.True(world.Hosted.Solids.Remove(cellar));
        world.Hosted.Solids.Add([new Aabb(new Double3(3, 2, 3), new Double3(6, Flat.Top, 6))], 0);
        Assert.True(world.Pick(Eye, Down, 50).IsSolid);

        // Values from a network command are safe.
        Assert.False(world.Pick(new Double3(double.NaN, 0, 0), Down, 50).Hit || world.Pick(Eye, default, 50).Hit
            || world.Pick(Eye, Down, double.NaN).Hit || world.Pick(Eye, Down, -1).Hit);
        Assert.True(world.Pick(Eye, Down, double.PositiveInfinity).Hit);
    }

    [Test]
    public static void ObjectsStopBodiesAndBlocks()
    {
        using var test = new TestWorld();
        using GameWorld world = test.Open();
        world.LoadArea(Eye);
        BodyMover mover = world.CreateMover(new BodySettings(0.3, 1.8));
        var body = new BodyState { Feet = new Double3(4.5, 15, 4.5) };
        int house = world.Hosted.Solids.Add([new Aabb(new Double3(3, 9, 3), new Double3(6, 12.5, 6))], 0);
        for (int i = 0; i < 120; i++) mover.Step(ref body, 1.0 / 60);
        Assert.Near(12.5, body.Feet.Y, 0.001);

        RaycastHit ground = world.Raycast(new Double3(2.5, 20, 4.5), Down, 50);
        RaycastHit side = ground with { Normal = Int3.UnitY, Cell = new Int3(4, Flat.Top - 1, 4) };
        Assert.False(world.TryBuild(in side, test.Blocks.Brick, default), "the object fills this cell");
        Assert.True(world.TryBuild(in ground, test.Blocks.Brick, default));
        Assert.True(world.Hosted.Solids.Remove(house));
        Assert.True(world.TryBuild(in side, test.Blocks.Brick, default));
    }
}
