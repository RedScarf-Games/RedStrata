using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Lighting.Tests;

/// <summary>Timing of the light, run with <c>--category bench</c> in Release. It prints numbers and checks nothing.</summary>
public sealed class LightBench
{
    private const double Budget = 3;

    [Test(Category = "bench")]
    public void Radius16()
    {
        Run(4, caves: true, workers: 2, show: false);
        foreach (bool caves in new[] { true, false })
        {
            foreach (int workers in new[] { 1, JobScheduler.DefaultWorkerCount })
            {
                Run(16, caves, workers, show: true);
            }
        }
    }

    [Test(Category = "bench")]
    public void Radius32()
    {
        Run(4, caves: true, workers: 2, show: false);
        Run(32, caves: true, JobScheduler.DefaultWorkerCount, show: true);
        Run(32, caves: false, JobScheduler.DefaultWorkerCount, show: true);
    }

    /// <summary>A game that loads: 60 pumps per second while the terrain is generated.</summary>
    [Test(Category = "bench")]
    public void Paced()
    {
        Run(4, caves: true, workers: 2, show: false);
        foreach (int workers in new[] { 1, JobScheduler.DefaultWorkerCount })
        {
            using var jobs = new JobScheduler(workers);
            (VoxelWorld world, LightPropsResolver light) = Create(jobs, caves: true, 16);
            using var streamer = new ColumnStreamer(world, jobs, static (_, _) => true, 16);
            streamer.EnableLight(light);
            streamer.SetFocus([new Double3(8, 80, 8)]);
            var pumps = new List<double>();
            long start = Stopwatch.GetTimestamp();
            double near = 0;
            while (!AllReady(streamer, 16))
            {
                pumps.Add(Time(() => streamer.Pump(Budget)));
                if (near == 0 && AllReady(streamer, 2))
                {
                    near = Stopwatch.GetElapsedTime(start).TotalSeconds;
                }

                while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < pumps.Count * 1000.0 / 60)
                {
                    Thread.Sleep(1);
                }
            }

            Print($"60 pumps/s with terrain, caves, {workers} workers: radius 2 in {near:F2} s, radius 16 in {Stopwatch.GetElapsedTime(start).TotalSeconds:F2} s", pumps);
        }
    }

    /// <summary>Without a terrain cache and without workers, 20 000 visits per step.</summary>
    [Test(Category = "bench")]
    public void Headless()
    {
        for (int pass = 0; pass < 2; pass++)
        {
            (VoxelWorld world, LightPropsResolver light) = Create(null, caves: true, 4);
            using var streamer = new ColumnStreamer(world, null, static (_, _) => true, 4);
            streamer.EnableLight(light);
            streamer.SetFocus([new Double3(8, 80, 8)]);
            var pumps = new List<double>();
            while (!AllReady(streamer, 4))
            {
                pumps.Add(Time(() => streamer.PumpVisits(20_000)));
            }

            if (pass == 1)
            {
                Print("headless radius 4, caves, no terrain cache, 20 000 visits", pumps);
            }
        }
    }

    private static void Run(int radius, bool caves, int workers, bool show)
    {
        using var jobs = new JobScheduler(workers);
        (VoxelWorld world, LightPropsResolver light) = Create(jobs, caves, radius);
        TerrainCache terrain = world.Terrain!;
        for (int z = -radius - 2; z <= radius + 2; z++)
        {
            for (int x = -radius - 2; x <= radius + 2; x++)
            {
                terrain.Request(x, z);
            }
        }

        while (terrain.InFlight > 0)
        {
            terrain.Pump();
            Thread.Sleep(1);
        }

        using var streamer = new ColumnStreamer(world, jobs, static (_, _) => true, radius);
        streamer.EnableLight(light);
        streamer.SetFocus([new Double3(8, 80, 8)]);
        var pumps = new List<double>();
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        while (!(AllReady(streamer, radius) && streamer.IsSettled))
        {
            pumps.Add(Time(() => streamer.Pump(Budget)));
            Thread.Yield();
        }

        double wall = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        var edits = new List<double>();
        var random = new Random(1);
        for (int i = 0; i < 200; i++)
        {
            int x = random.Next(-30, 30), z = random.Next(-30, 30), y = random.Next(20, 60);
            if (i % 2 == 0)
            {
                world.Excavate(new Int3(x, y, z));
            }
            else
            {
                world.Fill(new Int3(x, y, z), new MaterialId(2)); // the lamp
            }

            double ms = 0;
            do
            {
                ms += Time(() => streamer.Pump(Budget));
            }
            while (!streamer.IsSettled);

            edits.Add(ms);
        }

        if (show)
        {
            Print($"radius {radius}, {(caves ? "caves" : "plain")}, {workers} workers: wall {wall:F0} ms, {allocated >> 20} MB on the main thread, slots {(streamer.Light!.Jobs?.Bytes ?? 0) >> 10} KB", pumps);
            Print("  one edit", edits);
        }
    }

    private static double Time(Action action)
    {
        double pause = GC.GetTotalPauseDuration().TotalMilliseconds;
        long start = Stopwatch.GetTimestamp();
        action();
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return ms - (GC.GetTotalPauseDuration().TotalMilliseconds - pause);
    }

    private static void Print(string name, List<double> ms)
    {
        double total = 0;
        foreach (double m in ms)
        {
            total += m;
        }

        ms.Sort();
        Console.WriteLine($"{name}: {ms.Count} calls, {total:F0} ms in all, median {ms[ms.Count / 2]:F2}, 99% {ms[ms.Count * 99 / 100]:F2}, max {ms[^1]:F2} ms");
    }

    private static bool AllReady(ColumnStreamer streamer, int radius)
    {
        for (int z = -radius; z <= radius; z++)
        {
            for (int x = -radius; x <= radius; x++)
            {
                if (!streamer.IsReady(x, z))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static (VoxelWorld World, LightPropsResolver Light) Create(JobScheduler? jobs, bool caves, int radius)
    {
        var materials = new MaterialRegistry();
        MaterialId rock = materials.RegisterMaterial("b:rock", MaterialFlags.Solid | MaterialFlags.Opaque);
        MaterialId lamp = materials.RegisterMaterial("b:lamp", MaterialFlags.Solid);
        var world = new VoxelWorld(new WorldLayout(-64, 192), materials, new Hills(rock, lamp, caves));
        if (jobs is not null)
        {
            int side = (2 * (radius + 5)) + 1;
            world.EnableTerrainCache(jobs, side * side);
        }

        return (world, (in CellInfo c) => c.Material == rock ? new LightProps(0, 15) : c.Material == lamp ? new LightProps(14, 0) : default);
    }

    /// <summary>Hills of 26 to 102 metres above a floor at -64; with caves and lamps in them if wanted.</summary>
    private sealed class Hills(MaterialId rock, MaterialId lamp, bool caves) : IBaseField
    {
        public GeneratorKey Key => new("bench:hills", 1);

        public void SampleColumn(int x, int z, ref ColumnSample sample)
        {
            sample.Clear();
            sample.Surface = Fixed.FromCells(Height(x, z));
        }

        public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample)
        {
            if (y >= Height(x, z))
            {
                return default;
            }

            if (!caves || y < -60 || !IsCave(x, y, z))
            {
                return rock;
            }

            return ((x * 73856093) ^ (y * 19349663) ^ (z * 83492791)) % 4001 == 0 ? lamp : default;
        }

        public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => default;

        private static int Height(int x, int z) =>
            64 + (int)((20 * Math.Sin(x * 0.03)) + (18 * Math.Cos(z * 0.041))) + (((x * 7) ^ (z * 3)) & 1);

        private static bool IsCave(int x, int y, int z) =>
            Math.Sin(x * 0.11) + Math.Sin((y * 0.17) + (x * 0.02)) + Math.Sin((z * 0.13) + (y * 0.03)) > 1.1;
    }
}
