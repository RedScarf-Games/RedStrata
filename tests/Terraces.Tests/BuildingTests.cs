using System;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Physics.Character;
using RedStrata.Testing;

namespace Terraces.Tests;

public sealed class BuildingTests
{
    private const int House = 0, Barn = 1, Garden = 3;

    /// <summary>The middle of a region, corners and edges of regions, and places with negative coordinates.</summary>
    private static readonly (int X, int Z)[] Places = [(60, 60), (3, 2), (0, 0), (127, -64), (-129, 127), (-200, -77)];

    [Test]
    public void ABuildingStopsBodiesAndThePointerBeforeAndAfterAReload()
    {
        foreach ((int x, int z) in Places)
        {
            for (int turns = 0; turns < 4; turns++)
            {
                using var land = new TestLand(x, z);
                Building house = land.Build(House, x, z, turns);
                Check(land, house, "new");
                Assert.True(land.World.Save().Ok, "saved");
                land.Reopen(x, z);
                Check(land, house, "after opening again");
            }
        }

        static void Check(TestLand land, Building house, string when)
        {
            string where = $"{house} {when}";
            Double3 middle = house.Position;
            PickHit pick = land.PickDown(middle.X, middle.Z);
            Assert.True(land.Village.Buildings.TryGet(pick, out Building hit) && hit == house, "the pointer: " + where);
            Assert.Near(house.Level.Metres + 5, pick.Point.Y, 1e-6, "the ridge: " + where);

            // On the edge of the floor in front of the house: it can walk along the wall and not through it.
            var front = new Double3(Math.Sin(house.Yaw), 0, Math.Cos(house.Yaw));
            var along = new Double3(front.Z, 0, -front.X);
            var body = new BodyState { Feet = middle + (front * 2.25) + new Double3(0, 0.12, 0) };
            Double3 beside = land.Walk(body, along * 2, seconds: 0.5).Feet - body.Feet, into = land.Walk(body, front * -4, seconds: 1).Feet - body.Feet;
            Assert.Near(1, Double3.Dot(beside, along), 0.15, "along the wall: " + where);
            Assert.Near(0.05, into.Length, 0.02, "into the wall: " + where);
        }
    }

    [Test]
    public void TheLandUnderABuildingIsLevelAndStaysSo()
    {
        foreach ((int x, int z) in Places)
        {
            using var land = new TestLand(x, z);
            Building barn = land.Build(Barn, x, z, 1);
            Assert.Equal((6, 9), (barn.Width, barn.Depth));
            land.Stroke(Tool.Dig, x, z, 16);
            land.Stroke(Tool.Raise, x + 6, z, 16);
            for (int cz = barn.Z; cz < barn.Z + barn.Depth; cz++)
            {
                for (int cx = barn.X; cx < barn.X + barn.Width; cx++) Assert.Equal(barn.Level, land.Height(cx, cz), $"column {cx}, {cz}");
            }
        }
    }

    [Test]
    public void FootprintsDoNotOverlap()
    {
        foreach ((int x, int z) in Places)
        {
            using var land = new TestLand(x, z);
            Building barn = land.Build(Barn, x, z);
            for (int turns = 0; turns < 2; turns++)
            {
                for (int dz = -9; dz <= 9; dz++)
                {
                    for (int dx = -9; dx <= 9; dx++)
                    {
                        Refusal refusal = land.Village.Builder.Plan(House, x + dx, z + dz, turns, out Building plan);
                        bool overlaps = plan.X < barn.X + barn.Width && plan.X + plan.Width > barn.X && plan.Z < barn.Z + barn.Depth && plan.Z + plan.Depth > barn.Z;
                        Assert.Equal(overlaps, refusal == Refusal.Building, $"{plan} beside {barn}: {refusal}");
                    }
                }
            }
        }
    }

    [Test]
    public void ABuildingInAnUnloadedRegionIsInTheWayToo()
    {
        using var land = new TestLand(-3, 40);

        // Its lowest column is in the region on the left, and it reaches into the region on the right.
        Building barn = land.Build(Barn, 0, 40);
        Assert.True(barn.X < 0 && barn.X + barn.Width > 0, "across the border");
        land.GoAway();
        Assert.False(land.World.CanEdit(new Int3(barn.X, 0, barn.Z)), "the land has left memory");
        Assert.True(land.Village.Buildings.IsFree(barn.X, barn.Z, barn.Width, barn.Depth), "and the building with it");

        Assert.Equal(Refusal.Building, land.Village.Builder.Plan(Garden, 4, 40, 0, out Building plan));
        Assert.True(plan.X >= 0, "the place itself is only in the region on the right");
        Assert.Equal(Refusal.Building, land.Village.Builder.Plan(Garden, -6, 40, 0, out _));
        land.World.LoadArea(new Double3(0, 0, 40));
        Assert.True(land.Village.Buildings.TryGet(land.PickDown(barn.Position.X, barn.Position.Z), out Building hit) && hit == barn, "it is back");
    }

    [Test]
    public void APlanTellsWhyNot()
    {
        using var land = new TestLand();
        land.Works.Begin(Tool.Road, 0, 0, 1);
        land.Works.End();
        Assert.Equal(Refusal.Road, land.Village.Builder.Plan(House, 3, 2, 0, out _));
        Assert.Equal(Refusal.None, land.Village.Builder.Plan(House, 4, 2, 0, out _));
        for (int i = 0; i < 10; i++) land.Stroke(Tool.Dig, 20, 20, 2);
        Assert.Equal(Refusal.Steep, land.Village.Builder.Plan(House, 20, 20, 0, out _));
    }

    [Test]
    public void OneUndoRestoresLandBuildingsAndRoads()
    {
        foreach ((int x, int z) in Places)
        {
            using var land = new TestLand(x, z);
            ulong natural = land.Hash(x, z, 20);
            Building house = land.Build(House, x, z, 3);
            ulong level = land.Hash(x, z, 20);
            Assert.False(natural == level, "the land was levelled");

            land.Works.Begin(Tool.Road, x + 8, z, 3);
            land.Works.MoveTo(x, z);
            land.Works.End();
            Assert.True(land.Village.Roads[x + 8, z], "a road");
            Assert.False(land.Village.Roads[x, z], "but not under the house");

            land.Village.Builder.Remove(house);
            Assert.True(land.PickDown(house.Position.X, house.Position.Z).Land.Hit, "removed");
            Assert.Equal(level, land.Hash(x, z, 20), "the land stays level");
            land.GoAway();

            Assert.True(land.Village.History.Undo(), "undo the removal");
            land.World.LoadArea(new Double3(x, 0, z));
            Assert.True(Stands(land, house), "it is back");
            Assert.True(land.Village.Roads[x + 8, z], "the road is not touched");
            Assert.True(land.Village.History.Undo(), "undo the road");
            Assert.False(land.Village.Roads[x + 8, z], "no road");
            Assert.True(Stands(land, house), "the house is not touched");
            Assert.True(land.Village.History.Undo(), "undo the house");
            Assert.False(Stands(land, house), "no house");
            Assert.Equal(natural, land.Hash(x, z, 20), "the land as it was");
            Assert.False(land.Village.History.CanUndo, "nothing more");

            Assert.True(land.World.Save().Ok, "saved");
            land.Reopen(x, z);
            Assert.False(Stands(land, house), "nor after opening again");
            Assert.Equal(natural, land.Hash(x, z, 20), "after opening again");
        }

        static bool Stands(TestLand land, Building house) =>
            land.Village.Buildings.TryGet(land.PickDown(house.Position.X, house.Position.Z), out Building hit) && hit == house;
    }

    [Test]
    public void RoadsAreSavedWithTheirRegion()
    {
        foreach ((int x, int z) in Places)
        {
            using var land = new TestLand(x, z);
            land.Stroke(Tool.Road, x, z, 9);
            land.Stroke(Tool.Remove, x, z, 3);
            Check(land);
            land.GoAway();
            Assert.False(land.Village.Roads[x + 3, z], "gone with the region");
            land.World.LoadArea(new Double3(x, 0, z));
            Check(land);
            land.Reopen(x, z);
            Check(land);

            void Check(TestLand there)
            {
                for (int dz = -6; dz <= 6; dz++)
                {
                    for (int dx = -6; dx <= 6; dx++)
                    {
                        int far = Math.Max(Math.Abs(dx), Math.Abs(dz));
                        Assert.Equal(far is > 1 and <= 4, there.Village.Roads[x + dx, z + dz], $"{x} + {dx}, {z} + {dz}");
                    }
                }
            }
        }
    }
}
