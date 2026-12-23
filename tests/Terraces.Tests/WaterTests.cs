using System;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Hosting;
using RedStrata.Testing;
using RedStrata.World;

namespace Terraces.Tests;

public sealed class WaterTests
{
    private const int House = 0;

    /// <summary>The middle of a region, corners and edges of regions, and places with negative coordinates.</summary>
    private static readonly (int X, int Z)[] Places = [(60, 60), (0, 0), (127, -64), (-129, 127)];

    [Test(Category = "slow")]
    public void ADayGivesTheSameWaterTwiceAndLosesNone()
    {
        (ulong, long) first = Day(), second = Day();
        Assert.Equal(first, second, "the same day again");

        static (ulong, long) Day()
        {
            using var land = new TestLand(60, 60);
            const int minute = 60, hour = 60 * minute;
            MakeStream(land, 60, 60);
            for (int part = 0; part < 4; part++)
            {
                land.Works.Place(Source.Spring, 60, 60);
                land.Run(5 * minute, 60, 60);
                CheckSum(land);
                land.Works.Place(Source.None, 60, 60); // The spring dries up, and the water comes to rest.
                land.Stroke(Tool.Dig, 70 + (10 * part), 40, 8);
                land.Run((6 * hour) - (5 * minute), 60, 60);
                CheckSum(land);
                Assert.Equal(0, land.Village.Water.AwakeChunks, "rest");
            }

            return (land.WaterHash(60, 60, 60), land.Village.Water.Total());
        }
    }

    [Test]
    public void WaterIsNeitherMadeNorLostAndRunsTheSameWayTwice()
    {
        foreach ((int x, int z) in Places)
        {
            var hashes = new ulong[2];
            for (int run = 0; run < 2; run++)
            {
                using var land = new TestLand(x, z);
                MakeStream(land, x, z);
                for (int i = 0; i < 6; i++)
                {
                    land.Run(20, x, z);
                    CheckSum(land);
                    land.Stroke(Tool.Dig, x + (4 * i), z, 6); // It digs in the water.
                    land.Stroke(Tool.Raise, x - (4 * i), z + 4, 5);
                }

                hashes[run] = land.WaterHash(x, z, 60);
            }

            Assert.Equal(hashes[0], hashes[1], $"at {x}, {z}");
        }
    }

    [Test]
    public void SavingInTheMiddleChangesNothing()
    {
        foreach ((int x, int z) in Places)
        {
            using var land = new TestLand(x, z);
            using var other = new TestLand(x, z);
            MakeStream(land, x, z);
            MakeStream(other, x, z);
            land.Run(120, x, z);
            other.Run(60, x, z);
            Assert.True(other.Village.Water.AwakeChunks > 0, "the water is still moving");
            Assert.True(other.World.Save().Ok, "saved");
            ulong before = other.WaterHash(x, z, 60);
            other.Reopen(x, z);
            Assert.Equal(before, other.WaterHash(x, z, 60), "all of it is saved");
            other.Run(60, x, z);
            Assert.Equal(land.WaterHash(x, z, 60), other.WaterHash(x, z, 60), $"the same end at {x}, {z}");
        }
    }

    [Test]
    public void WaterWaitsWhileTheLandIsAway()
    {
        using var land = new TestLand();
        land.Works.Place(Source.Spring, 0, 0);
        land.Run(30, 0, 0);
        long total = land.Village.Water.Total();
        land.GoAway();
        land.GoAway(); // The water ran on for a moment, so the region had to be written once more.
        Assert.Equal(0, land.Village.Water.DepthAt(0, 0), "gone with the region");
        land.World.LoadArea(default);
        Assert.Equal(Source.Spring, land.Village.Water.SourceAt(0, 0));
        Assert.True(land.Village.Water.Total() >= total, "the water is back");
    }

    [Test]
    public void ALakeIsLevelAndADitchEmptiesIt()
    {
        foreach ((int x, int z) in Places)
        {
            using var land = new TestLand(x, z);
            MakeBasin(land, x, z);
            Fixed bed = land.Height(x, z);
            land.Works.Place(Source.Spring, x, z);
            land.Run(300, x, z);
            double lake = Surface(land, x, z);
            Assert.True(lake - bed.Metres is > 0.9 and < 1.1, $"a metre deep: {lake - bed.Metres}");
            for (int i = -5; i <= 5; i++)
            {
                Assert.Near(lake, Surface(land, x + i, z), 0.05, $"level along X at {i}");
                Assert.Near(lake, Surface(land, x, z + i), 0.05, $"level along Z at {i}");
            }

            // A ditch below the bed, with a drain at its end.
            land.Works.Place(Source.None, x, z);
            Assert.Equal(0, land.Village.Water.DepthAt(x + 12, z), "dry outside");
            land.Works.Begin(Tool.Dig, x + 4, z, 2);
            land.Works.MoveTo(x + 20, z);
            land.Works.End();
            land.Works.Place(Source.Drain, x + 20, z);
            land.Run(2, x, z);
            Assert.True(land.Village.Water.DepthAt(x + 12, z) > Water.Visible, "it runs through the ditch");
            land.Run(300, x, z);
            Assert.True(Surface(land, x, z) < lake - 0.8, "and the lake is empty");
            CheckSum(land);
        }

        static double Surface(TestLand land, int x, int z) => land.Height(x, z).Metres + (land.Village.Water.DepthAt(x, z) / (double)Water.Metre);
    }

    [Test]
    public void ADrainTakesWhatASpringGives()
    {
        using var land = new TestLand();
        MakeBasin(land, 0, 0);
        land.Works.Place(Source.Spring, 3, 0);
        land.Works.Place(Source.Drain, -3, 0);
        land.Run(120, 0, 0);
        Water water = land.Village.Water;
        long taken = water.Taken, given = water.Given;
        land.Run(10, 0, 0);
        Assert.Equal(10L * Land.StepsPerSecond * Water.SpringRate, water.Given - given, "the spring runs without a stop");
        Assert.Near(water.Given - given, water.Taken - taken, Water.SpringRate, "and all of it goes");
        land.Works.Place(Source.None, 3, 0);
        land.Run(600, 0, 0);
        Assert.Equal(0, water.AwakeChunks, "rest");
        Assert.True(water.Total() < 0.1 * Water.Metre * 20 * 20, "almost nothing is left");
    }

    [Test]
    public void NothingIsBuiltInWater()
    {
        using var land = new TestLand();
        MakeBasin(land, 0, 0);
        land.Works.Place(Source.Spring, 0, 0);
        Assert.Equal(Refusal.Water, land.Village.Builder.Plan(House, 0, 0, 0, out _), "on the spring");
        land.Run(60, 0, 0);
        Assert.Equal(Refusal.Water, land.Village.Builder.Plan(House, 4, 4, 0, out _), "in the lake");
        land.Stroke(Tool.Road, 4, 4, 1);
        Assert.False(land.Village.Roads[4, 4], "no road in the lake");

        Building house = land.Build(House, 40, 40);
        land.Works.Place(Source.Spring, 40, 40);
        Assert.Equal(Source.None, land.Village.Water.SourceAt(40, 40), "no spring under " + house);
    }

    [Test]
    public void SpringsAreRemovedAndUndone()
    {
        using var land = new TestLand();
        Water water = land.Village.Water;
        History history = land.Village.History;
        land.Works.Place(Source.Spring, 2, 2);
        land.Works.Place(Source.Drain, 2, 2);
        land.Stroke(Tool.Remove, 2, 2, 3);
        Assert.Equal(Source.None, water.SourceAt(2, 2));
        Assert.True(history.Undo(), "undo the removal");
        Assert.Equal(Source.Drain, water.SourceAt(2, 2));
        Assert.True(history.Undo(), "undo the drain");
        Assert.Equal(Source.Spring, water.SourceAt(2, 2));
        Assert.True(history.Undo(), "undo the spring");
        Assert.Equal(Source.None, water.SourceAt(2, 2));
        Assert.False(history.CanUndo, "nothing more");
    }

    [Test]
    public void AFloodIsWorkedOffInParts()
    {
        // Far more water than fits one step: a spring in every fourth column of 24 x 24 chunks would wake them all.
        using var land = new TestLand(60, 60);
        for (int z = -40; z < 160; z += 8)
        {
            for (int x = -40; x < 160; x += 8) land.Works.Place(Source.Spring, x, z);
        }

        Water water = land.Village.Water;
        long given = 0;
        for (int i = 0; i < 400; i++)
        {
            land.World.Step(new Double3(60, 0, 60));
            Assert.True(water.Given - given <= Water.MaxChunksPerStep * 4L * Water.SpringRate, "the springs of the chunks of one step");
            given = water.Given;
        }

        Assert.True(water.AwakeChunks > Water.MaxChunksPerStep, $"{water.AwakeChunks} chunks wait");
        CheckSum(land);
    }

    [Test]
    public void DamagedWaterIsRefused()
    {
        var region = new RegionPos(0, 0);
        Refused([70], "a chunk outside of the region");
        Refused([0, 3], "an unknown source and an early end");
        Refused([0, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F], "too much water");

        void Refused(byte[] data, string what)
        {
            IRegionData water = new Water();
            Assert.Throws<WireFormatException>(() => water.Read(region, 1, data), what);
        }
    }

    /// <summary>A spring on a slope with a ditch, and a drain at some distance.</summary>
    private static void MakeStream(TestLand land, int x, int z)
    {
        land.Stroke(Tool.Dig, x, z, 5);
        for (int i = 0; i < 12; i++) land.Stroke(Tool.Dig, x + i, z + (i / 2), 3);
        land.Works.Place(Source.Spring, x, z);
        land.Works.Place(Source.Drain, x + 12, z + 6);
    }

    /// <summary>A level bed of 13 x 13 columns two metres below the ground, with a wall around it.</summary>
    private static void MakeBasin(TestLand land, int x, int z)
    {
        for (int i = 0; i < 4; i++) land.Stroke(Tool.Raise, x, z, 16);
        for (int i = 0; i < 4; i++) land.Stroke(Tool.Dig, x, z, 13);
    }

    private static void CheckSum(TestLand land)
    {
        Water water = land.Village.Water;
        Assert.Equal(water.Given - water.Taken, water.Total(), "all water comes from the springs and goes into the drains");
        Assert.True(water.Total() > 0, "there is water");
    }
}
