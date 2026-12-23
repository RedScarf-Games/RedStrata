using System;
using System.Diagnostics;
using System.Threading;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;

namespace Delve.Game.Tests;

/// <summary>Tests for worker-thread terrain generation in the game.</summary>
public sealed class TerrainCacheTests
{
    private static void WaitReady(DelveGame g)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < 10)
        {
            g.Update(DelveGame.Step, TestWorld.Idle());
            if (AreaReady(g)) return;
            Thread.Sleep(1);
        }
    }

    private static bool AreaReady(DelveGame g)
    {
        int cx = (int)Math.Floor(g.Player.Feet.X / 16.0);
        int cz = (int)Math.Floor(g.Player.Feet.Z / 16.0);
        return g.World.Voxels.Terrain!.IsAreaReady(cx, cz) && g.Columns.IsReady(cx, cz);
    }

    [Test]
    public void PlayerAreaBecomesReady()
    {
        using DelveGame g = TestWorld.Open(3);
        Assert.True(g.World.Voxels.Terrain != null, "terrain cache enabled");
        WaitReady(g);
        Assert.True(AreaReady(g), "player 3x3 area and section should become ready");
    }

    /// <summary>The view meshes the shown columns and reads one more around them.</summary>
    private static void AssertLitArea(DelveGame g, bool paused = false)
    {
        int cx = (int)Math.Floor(g.Player.Feet.X / 16.0), cz = (int)Math.Floor(g.Player.Feet.Z / 16.0);
        int r = g.Columns.Radius + 1;
        int missing = 0;
        var sw = Stopwatch.StartNew();
        do
        {
            if (paused) g.Columns.Pump(3); // what the view does in every frame
            else g.Update(DelveGame.Step, TestWorld.Idle());
            missing = 0;
            for (int x = -r; x <= r; x++)
            {
                for (int z = -r; z <= r; z++)
                {
                    if (!g.Columns.IsReady(cx + x, cz + z)) missing++;
                }
            }
        }
        while (missing > 0 && sw.Elapsed.TotalSeconds < 300);
        Assert.Equal(0, missing, "columns without terrain or light");
    }

    [Test]
    public void LightReachesOneChunkBeyondTheRenderDistance()
    {
        using DelveGame g = TestWorld.Open(3);
        g.Columns.Radius = 2;
        AssertLitArea(g);
        int lit = g.Columns.Light!.ColumnCount;

        g.Teleport(g.Player.Feet + new Double3(16 * 40, 0, 0));
        AssertLitArea(g);
        Assert.True(g.Columns.Light!.ColumnCount <= lit, "old columns released");
    }

    [Test]
    public void ALargerRenderDistanceLoadsWhilePaused()
    {
        using DelveGame g = TestWorld.Open(3);
        long tick = g.Clock.Tick;
        g.Columns.Radius = 2;
        AssertLitArea(g, paused: true);
        g.Columns.Radius = 3;
        AssertLitArea(g, paused: true);
        Assert.Equal(tick, g.Clock.Tick, "the game stands still");
    }

    [Test(Category = "slow")]
    public void TheLargestRenderDistanceFitsTheTerrainAndLightLimits()
    {
        using DelveGame g = TestWorld.Open(3);
        Assert.Equal(DelveSettings.MaxRenderDistance, g.Columns.MaxRadius);
        g.Columns.Radius = g.Columns.MaxRadius;
        AssertLitArea(g);
        g.Teleport(g.Player.Feet + new Double3(16 * 3, 0, 0));
        AssertLitArea(g);
    }

    [Test]
    public void CachedCellsMatchGenerator()
    {
        using DelveGame cached = TestWorld.Open(3);
        using DelveGame plain = TestWorld.Open(3); // never updated: reads fall back to the generator
        WaitReady(cached);
        Int3 o = new Int3((int)Math.Floor(cached.Player.Feet.X), 0, (int)Math.Floor(cached.Player.Feet.Z));
        int mismatches = 0;
        for (int dx = -20; dx <= 20; dx += 3)
        {
            for (int dz = -20; dz <= 20; dz += 3)
            {
                for (int y = -120; y <= 120; y += 5)
                {
                    var c = new Int3(o.X + dx, y, o.Z + dz);
                    if (cached.World.Voxels.Solid(c) != plain.World.Voxels.Solid(c)) mismatches++;
                }
            }
        }
        Assert.True(mismatches == 0, $"{mismatches} cells differ between cached and generator reads");
    }

    [Test]
    public void DisposeWithJobsInFlightIsSafe()
    {
        DelveGame g = TestWorld.Open(5);
        g.Update(DelveGame.Step, TestWorld.Idle());
        g.Dispose();
        g.Dispose();
    }
}
