using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Testing;

namespace Terraces.Tests;

/// <summary>The game on smooth land: what it draws and builds goes by the slopes and not by the steps below them.</summary>
public sealed class SlopeTests
{
    private const double Unit = 1.0 / 256;

    [Test]
    public void TheHeightOfTheGroundIsWhereThePointerHitsIt()
    {
        using var land = new TestLand(smooth: true);
        land.Stroke(Tool.Dig, 0, 0, 9); // Slopes at its edge, and a cliff where the hill is high.
        int slopes = 0;
        for (int i = 0; i < 900; i++)
        {
            (double x, double z) = (-15 + ((i % 30) * 1.013) + 0.11, -15 + ((i / 30) * 1.013) + 0.07);
            PickHit hit = land.PickDown(x, z);
            double ground = Heights.At(land.World.Voxels, x, z)!.Value;
            Assert.Near(hit.Point.Y, ground, 2 * Unit, $"at {x}, {z}");
            if (Math.Abs(ground - land.Height((int)Math.Floor(x), (int)Math.Floor(z)).Metres) > Unit) slopes++;
        }

        Assert.True(slopes > 100, $"points on a slope: {slopes}");
    }

    [Test]
    public void OnStepsTheHeightIsThatOfTheColumn()
    {
        using var land = new TestLand();
        for (int x = -20; x < 20; x++)
        {
            Assert.Near(land.Height(x, 3).Metres, Heights.At(land.World.Voxels, x + 0.9, 3.2)!.Value, 0);
            Assert.True(Heights.TryGetCorners(land.World.Voxels, x, 3, out GroundCorners corners) && corners.Lowest == corners.Highest);
        }
    }

    [Test]
    public void SlopesDoNotChangeTheSavedLand()
    {
        using TestLand smooth = new(smooth: true), steps = new();
        Assert.Equal(steps.Hash(0, 0, 30), smooth.Hash(0, 0, 30));
        smooth.Stroke(Tool.Raise, 3, 3, 7);
        steps.Stroke(Tool.Raise, 3, 3, 7);
        Assert.Equal(steps.Hash(0, 0, 30), smooth.Hash(0, 0, 30));
    }

    [Test]
    public void TheOutlineOfTheBrushLiesOnTheGround()
    {
        using var land = new TestLand(smooth: true);
        foreach (int size in (ReadOnlySpan<int>)[1, 2, 5, 16])
        {
            Brush brush = Brush.Around(4, -7, size);
            var ends = new List<Double3>();
            Heights.AddOutline(land.World.Voxels, brush, ends);
            double length = 0;
            for (int i = 0; i < ends.Count; i += 2)
            {
                (Double3 a, Double3 b) = (ends[i], ends[i + 1]);
                length += Math.Abs(a.X - b.X) + Math.Abs(a.Z - b.Z);
                if (a.X == b.X && a.Z == b.Z) continue; // Down a cliff.

                // Just inside of the brush, because beyond a cliff the ground is another one.
                Double3 middle = (a + b) * 0.5;
                double x = Math.Clamp(middle.X, brush.X + 1e-6, brush.X + size - 1e-6), z = Math.Clamp(middle.Z, brush.Z + 1e-6, brush.Z + size - 1e-6);
                Assert.Near(Heights.At(land.World.Voxels, x, z)!.Value, middle.Y, Unit, $"size {size} at {middle}");
            }

            Assert.Near(4 * size, length, 1e-9, "all four sides");
        }
    }

    [Test]
    public void AFloorIsLevelUpToTheWalls()
    {
        using var land = new TestLand(smooth: true);
        ulong before = land.Hash(0, 0, 30);
        Building house = land.Build(kind: 0, 4, 5);
        Assert.True(Heights.TryGetRange(land.World.Voxels, house.X, house.Z, house.Width, house.Depth, out Fixed low, out Fixed high));
        Assert.Equal((house.Level, house.Level), (low, high));

        Assert.True(land.Village.History.Undo());
        Assert.Equal(before, land.Hash(0, 0, 30), "one undo takes back the land around it too");
    }

    [Test]
    public void TheRangeOfAPlanIsThatOfTheSlopes()
    {
        using var land = new TestLand(smooth: true);
        Assert.True(Heights.TryGetRange(land.World.Voxels, -3, 2, 8, 6, out Fixed low, out Fixed high));
        for (double z = 2.05; z < 8; z += 0.3)
        {
            for (double x = -2.95; x < 5; x += 0.3)
            {
                double ground = Heights.At(land.World.Voxels, x, z)!.Value;
                Assert.True(ground >= low.Metres - 1e-9 && ground <= high.Metres + 1e-9, $"{ground} at {x}, {z} is outside of {low.Metres} to {high.Metres}");
            }
        }
    }
}
