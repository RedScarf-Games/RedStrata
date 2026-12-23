using System;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>The outline of a rectangle of columns over uneven land.</summary>
public sealed class OutlineTests
{
    private static readonly Camera Down = new(new Double3(0, 20, 0), 0, -1.5, 1.2, 64, 64);

    [Test]
    public void FollowsEverySideWithAStepBetweenColumns()
    {
        // 3 by 2 columns; the column at x = 12 is higher and the one at (10, 21) is missing.
        static double? Height(int x, int z) => x == 10 && z == 21 ? null : x == 12 ? 5 : 3;

        var ends = new Double3[Outline.MostPoints(3, 2)];
        int count = Outline.Build(ends, 10, 20, 3, 2, Height);
        Double3[] expected =
        [
            // z = 20: two columns, the step, the higher one.
            new(10, 3, 20), new(11, 3, 20), new(11, 3, 20), new(12, 3, 20), new(12, 3, 20), new(12, 5, 20), new(12, 5, 20), new(13, 5, 20),
            // z = 22, beside the columns of z = 21: the first is missing.
            new(11, 3, 22), new(12, 3, 22), new(12, 3, 22), new(12, 5, 22), new(12, 5, 22), new(13, 5, 22),
            // x = 10: the second column is missing, so there is no step to it.
            new(10, 3, 20), new(10, 3, 21),
            // x = 13, beside the columns of x = 12.
            new(13, 5, 20), new(13, 5, 21), new(13, 5, 21), new(13, 5, 22),
        ];
        Assert.SequenceEqual(expected, ends[..count]);
    }

    [Test]
    public void TheMostPointsAreEnough()
    {
        static double? Height(int x, int z) => (x + z) & 1;
        // A step at every column but the last of each side.
        var ends = new Double3[Outline.MostPoints(5, 4)];
        Assert.Equal(ends.Length - 8, Outline.Build(ends, -3, -2, 5, 4, Height));
        Assert.Equal(8, Outline.Build(ends, 0, 0, 1, 1, Height));
    }

    [Test]
    public void BadRectanglesAndHeightsAreRefused()
    {
        GlApi gl = FakeGl.Create();
        using var lines = new LineRenderer(gl);
        FakeGl.Recording = false; // it records the quads of the HUD only
        Func<int, int, double?> flat = (_, _) => 0;

        Assert.Throws<ArgumentNullException>(() => lines.DrawOutline(Down, 0, 0, 1, 1, null!, 0));
        foreach ((int x, int z, int width, int depth) in new[]
        {
            (0, 0, 0, 1), (0, 0, 1, 0), (0, 0, -1, 1), (0, 0, LineRenderer.MaxOutlineSide + 1, 1), (0, 0, 1, LineRenderer.MaxOutlineSide + 1),
            (int.MaxValue, 0, 1, 1), (0, int.MaxValue, 1, 1),
        })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => lines.DrawOutline(Down, x, z, width, depth, flat, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => lines.DrawOutline(Down, x, z, width, depth, 1.0, 0));
        }

        Assert.Throws<ArgumentException>(() => lines.DrawOutline(Down, 0, 0, 2, 2, (_, _) => double.NaN, 0));
        Assert.Throws<ArgumentException>(() => lines.DrawOutline(Down, 0, 0, 2, 2, double.PositiveInfinity, 0));

        lines.DrawOutline(Down, 0, 0, LineRenderer.MaxOutlineSide, LineRenderer.MaxOutlineSide, flat, 0);
        lines.DrawOutline(Down, -5, -5, 8, 8, flat, 0);
        long before = GC.GetAllocatedBytesForCurrentThread();
        lines.DrawOutline(Down, -5, -5, 8, 8, flat, 0);
        lines.DrawOutline(Down, -5, -5, 8, 8, 2.0, 0);
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }
}
