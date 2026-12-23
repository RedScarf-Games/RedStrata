using System;
using System.Collections.Generic;
using System.Diagnostics;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World.Voxels;

namespace RedStrata.World.Tests;

public sealed class VoxelQueryBench
{
    /// <summary>Times of reads of a world of full blocks, natural and edited, with the terrain cache as in a game.</summary>
    [Test(Category = "slow")]
    public void RayCollisionAndCellTimings()
    {
        var f = new VoxelFixture();
        VoxelWorld world = f.NewWorld(Fixed.FromCells(10));
        using var jobs = new JobScheduler(2);
        TerrainCache cache = world.EnableTerrainCache(jobs, 64);
        for (int i = 0; i < 16; i++) cache.Request(i & 3, i >> 2);
        while (cache.ReadyCount < 16)
        {
            cache.Pump();
            System.Threading.Thread.Sleep(1);
        }

        var random = new Random(5);
        for (int i = 0; i < 600; i++) world.SetSpan(new Int3(random.Next(64), random.Next(8, 14), random.Next(64)), i % 2 == 0 ? f.Dirt : default, default);
        var boxes = new List<Aabb>();
        double sink = 0;
        var times = new double[4];
        const int rounds = 25;
        var all = new double[4][];
        for (int k = 0; k < 4; k++) all[k] = new double[rounds];
        for (int round = 0; round < rounds; round++)
        {
            random = new Random(9);
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < 100_000; i++)
            {
                boxes.Clear();
                var at = new Double3(1 + random.NextDouble() * 60, 9 + random.NextDouble() * 4, 1 + random.NextDouble() * 60);
                world.CollectCollisionBoxes(new Aabb(at, at + new Double3(0.6, 1.8, 0.6)), boxes);
                sink += boxes.Count;
            }

            all[0][round] = Stopwatch.GetElapsedTime(start).TotalNanoseconds / 100_000;
            start = Stopwatch.GetTimestamp();
            for (int i = 0; i < 100_000; i++)
            {
                var from = new Double3(5 + random.NextDouble() * 50, 11 + random.NextDouble() * 4, 5 + random.NextDouble() * 50);
                sink += world.Raycast(from, new Double3(random.NextDouble() - 0.5, -random.NextDouble() * 0.3, random.NextDouble() - 0.5), 8, MaterialFlags.Solid).Distance;
            }

            all[1][round] = Stopwatch.GetElapsedTime(start).TotalNanoseconds / 100_000;
            start = Stopwatch.GetTimestamp();
            for (int i = 0; i < 2_000_000; i++) sink += world.Cell(new Int3(i & 63, 4 + (i >> 12 & 7), i >> 6 & 63)).Material.Value;
            all[2][round] = Stopwatch.GetElapsedTime(start).TotalNanoseconds / 2_000_000;
            start = Stopwatch.GetTimestamp();
            for (int i = 0; i < 5_000; i++) world.SetSpan(new Int3(i & 31, 20, i >> 5 & 31), (i >> 10 & 1) == 0 ? f.Dirt : default, default);
            all[3][round] = Stopwatch.GetElapsedTime(start).TotalNanoseconds / 5_000;
        }

        for (int k = 0; k < 4; k++)
        {
            Array.Sort(all[k]);
            times[k] = all[k][0]; // the fastest round: least disturbed by other programs
        }

        Console.WriteLine($"  collision {times[0]:0} ns, ray {times[1]:0} ns, cell {times[2]:0.0} ns, edit {times[3]:0} ns ({sink:0})");
    }
}
