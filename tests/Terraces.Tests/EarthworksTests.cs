using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World;

namespace Terraces.Tests;

public sealed class EarthworksTests
{
    /// <summary>The middle of a region, the corner of four regions, and places with negative coordinates.</summary>
    private static readonly (int X, int Z)[] Places = [(60, 60), (0, 0), (128, -128), (-129, 127), (-200, -77)];

    [Test]
    public void TheGroundHasStepsOfAQuarterMetre()
    {
        using var land = new TestLand();
        var parts = new HashSet<int>();
        for (int z = -40; z < 40; z++)
        {
            for (int x = -40; x < 40; x++) parts.Add(MathX.FloorMod(land.Height(x, z).Raw, Fixed.UnitsPerMetre));
        }

        Assert.True(parts.SetEquals([0, 64, 128, 192]), "whole, quarter, half and three quarters");
    }

    [Test]
    public void TheLevelIsTheNextHalfMetre()
    {
        using var land = new TestLand();
        (double Ground, double Dig, double Raise)[] cases = [(3, 2.5, 3.5), (3.25, 3, 3.5), (3.5, 3, 4), (-3, -3.5, -2.5), (-2.75, -3, -2.5)];
        foreach ((double ground, double dig, double raise) in cases)
        {
            Assert.Equal(dig, Earthworks.LevelFor(Tool.Dig, Fixed.FromMetres(ground)).Metres, $"dig at {ground}");
            Assert.Equal(raise, Earthworks.LevelFor(Tool.Raise, Fixed.FromMetres(ground)).Metres, $"raise at {ground}");
        }
    }

    [Test]
    public void AStrokeBringsExactlyTheBrushToTheLevel()
    {
        foreach ((int x, int z) in Places)
        {
            foreach (Tool tool in new[] { Tool.Dig, Tool.Raise })
            {
                foreach (int size in new[] { 1, 4, 9 })
                {
                    using var land = new TestLand(x, z);
                    Dictionary<(int X, int Z), TerrainSpan[]> before = land.Copy(x, z, reach: 12);
                    Fixed level = Earthworks.LevelFor(tool, land.Height(x, z));
                    land.Stroke(tool, x, z, size);

                    Brush brush = Brush.Around(x, z, size);
                    foreach (((int cx, int cz), TerrainSpan[] old) in before)
                    {
                        string where = $"{tool} {size} at {x}, {z}: column {cx}, {cz}";
                        bool inside = cx >= brush.X && cx < brush.X + size && cz >= brush.Z && cz < brush.Z + size;
                        if (!inside)
                        {
                            Assert.SequenceEqual(old, land.World.Voxels.ColumnSpans(cx, cz), where);
                            continue;
                        }

                        Fixed was = Top(old);
                        Fixed wanted = tool == Tool.Dig ? Fixed.Min(was, level) : Fixed.Max(was, level);
                        Assert.Equal(wanted, land.Height(cx, cz), where);
                    }

                    Assert.Equal(level, land.Height(x, z), "the column under the pointer");
                }
            }
        }
    }

    [Test]
    public void ALongStrokeKeepsItsLevel()
    {
        using var land = new TestLand();
        land.Works.Begin(Tool.Raise, 0, 0, 3);
        Fixed level = land.Works.Level;
        land.Works.MoveTo(29, 0);
        land.Works.End();
        for (int x = 0; x < 30; x++) Assert.True(land.Height(x, 0) >= level, $"column {x}");
    }

    [Test]
    public void UndoRestoresTheLastStrokeAndNothingElse()
    {
        foreach ((int x, int z) in Places)
        {
            using var land = new TestLand(x, z);
            land.Stroke(Tool.Raise, x, z, 7);
            Dictionary<(int X, int Z), TerrainSpan[]> before = land.Copy(x, z, reach: 14);

            // One stroke that touches some columns several times.
            land.Works.Begin(Tool.Dig, x, z, 5);
            land.Works.MoveTo(x + 5, z - 5);
            Assert.False(land.Village.History.CanUndo, "not while the stroke goes on");
            land.Works.End();
            Assert.False(Same(before, land.Copy(x, z, reach: 14)), "the stroke did something");

            Assert.True(land.Village.History.Undo(), "undo");
            Assert.True(Same(before, land.Copy(x, z, reach: 14)), $"as before the stroke at {x}, {z}");
            Assert.True(land.Village.History.Undo(), "the stroke before it");
            Assert.False(land.Village.History.Undo(), "there is nothing more");
        }
    }

    [Test]
    public void UndoWorksAfterTheLandHasLeftMemory()
    {
        using var land = new TestLand();
        ulong before = land.Hash(0, 0, 10);
        land.Stroke(Tool.Dig, 0, 0, 9);
        land.GoAway();
        Assert.False(land.World.CanEdit(default), "the land has left memory");

        Assert.True(land.Village.History.Undo(), "undo");
        land.Reopen();
        Assert.Equal(before, land.Hash(0, 0, 10));
    }

    [Test]
    public void TheSameLandIsThereAfterSavingAndOpening()
    {
        foreach ((int x, int z) in Places)
        {
            using var land = new TestLand(x, z);
            ulong natural = land.Hash(x, z, 24);
            land.Stroke(Tool.Raise, x, z, 16);
            for (int i = 0; i < 4; i++) land.Stroke(Tool.Dig, x - 9, z + 5, 9 - i);
            ulong shaped = land.Hash(x, z, 24);
            Assert.False(natural == shaped, "the land has changed");
            Assert.True(land.World.Save().Ok, "saved");

            land.Reopen(x, z);
            Assert.Equal(shaped, land.Hash(x, z, 24), $"at {x}, {z}");
        }
    }

    [Test]
    public void TheLandNeverEnds()
    {
        using var land = new TestLand();
        for (int i = 0; i < 200; i++) land.Stroke(Tool.Dig, 0, 0, 2);
        Assert.Equal(land.World.Voxels.Layout.MinY + 1.0, land.Height(0, 0).Metres, "a last metre stays");
        for (int i = 0; i < 250; i++) land.Stroke(Tool.Raise, 0, 0, 2);
        Assert.Equal((double)land.World.Voxels.Layout.MaxY, land.Height(0, 0).Metres, "up to the top of the world");
    }

    private static Fixed Top(TerrainSpan[] spans)
    {
        for (int i = spans.Length - 1; i >= 0; i--)
        {
            if (!spans[i].Material.IsAir) return spans[i].Surface;
        }

        throw new ArgumentException("There is no land in this column.");
    }

    private static bool Same(Dictionary<(int X, int Z), TerrainSpan[]> a, Dictionary<(int X, int Z), TerrainSpan[]> b)
    {
        foreach (((int, int) column, TerrainSpan[] spans) in a)
        {
            if (!spans.AsSpan().SequenceEqual(b[column])) return false;
        }

        return a.Count == b.Count;
    }
}
