using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Lighting;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Render.GL;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Generation;
using RedStrata.World.Generation.Reference;
using RedStrata.World.Voxels;

namespace RedStrata.View.Tests;

/// <summary>What far land of 4 km costs the main thread, with real terrain at 60 frames per second in a hidden window.</summary>
public sealed class FarTerrainBench
{
    [Test(Category = "bench")]
    public void OwnWork() => MakeTiles();

    [Test(Category = "bench")]
    public void FourKilometres()
    {
        Pictures();
        Run(new FarTerrainOptions().Detail);
    }

    /// <summary>The second run has a fourteenth of the time, because a tablet took 14 times as long as the PC for the same work.</summary>
    [Test(Category = "bench")]
    public void Moving()
    {
        Move(new FarTerrainOptions());
        Move(new FarTerrainOptions { UpdateMs = 1.0 / 14 });
    }

    private static void Move(FarTerrainOptions options)
    {
        using IDesktopWindow window = Win32GameWindow.Create(new GameWindowOptions { Title = "RedStrata far bench", Width = 1280, Height = 720, Hidden = true });
        var gl = new GlApi(window.GetProcAddress);
        var materials = new MaterialRegistry();
        WorldLayout layout = WorldLayout.Standard;
        GeneratedField field = GenerationGraph.Create(new HillsGenerator(), 7, layout, materials);
        using var jobs = new JobScheduler(4);
        var voxels = new VoxelWorld(layout, materials, field);
        voxels.EnableTerrainCache(jobs, 4096);
        using var columns = new ColumnStreamer(voxels, jobs, static (_, _) => true, 8);
        using var renderer = new VoxelRenderer(gl);
        int[] colors = Enumerable.Range(0, materials.MaterialCount).Select(i => (i * 0x3F1D2B) & 0xFFFFFF).ToArray();
        var eye = new Double3(0, 100, 0);
        columns.SetFocus([eye]);
        using var view = new WorldView(renderer, columns, BlockLooks.FromColors(materials, colors));
        using var far = new FarTerrain(gl, view, field, options: options);
        while (!far.IsComplete || !view.IsComplete)
        {
            view.Update(eye);
            far.Update(eye);
            Thread.Sleep(1);
        }

        var frames = new List<(double Ms, string What)>();
        FarTiles t = far.Tiles;
        long allocated = 0;
        for (int i = 0; i < 1800; i++)
        {
            long frame = Stopwatch.GetTimestamp();
            eye += new Double3(20 / 60.0, 0, 0);
            columns.SetFocus([eye]);
            view.Update(eye);
            (long uploads, long urgent, long version) = (t.UploadCount, t.UrgentCount, t.ShownVersion);
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            int gcs = GC.CollectionCount(0);
            long at = Stopwatch.GetTimestamp();
            far.Update(eye);
            double ms = Stopwatch.GetElapsedTime(at).TotalMilliseconds;
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            allocated += bytes;
            frames.Add((ms, $"{ms:f2} ms, {bytes >> 10} KB, {GC.CollectionCount(0) - gcs} gc, {t.UploadCount - uploads} uploads, {t.UrgentCount - urgent} urgent{(t.ShownVersion != version ? ", arranged" : "")}"));
            var camera = new Camera(eye, -Math.PI / 2, -0.2, Math.PI / 2.5, 1280, 720);
            var environment = new RenderEnvironment(0.6f, 0.7f, 0.9f, 2000, 4000, 1);
            renderer.BeginFrame(camera, environment);
            far.Draw(camera, environment);
            renderer.Render(camera, environment, clear: false);
            window.SwapBuffers();
            Thread.Sleep((int)Math.Max(0, 16.6 - Stopwatch.GetElapsedTime(frame).TotalMilliseconds));
        }

        double[] sorted = frames.Select(f => f.Ms).Order().ToArray();
        Console.WriteLine($"20 m/s, budget {options.UpdateMs:f2} ms: mean {sorted.Average():f3}, 95% {sorted[1710]:f3}, 99% {sorted[1782]:f3}, max {sorted[^1]:f3} ms, {allocated >> 20} MB allocated, {t.UploadCount} uploads, {t.UrgentCount} urgent in all");
        foreach ((_, string what) in frames.OrderByDescending(f => f.Ms).Take(12))
        {
            Console.WriteLine("  " + what);
        }
    }

    private static void MakeTiles()
    {
        var materials = new MaterialRegistry();
        GeneratedField field = GenerationGraph.Create(new HillsGenerator(), 7, WorldLayout.Standard, materials);
        int[] colors = Enumerable.Range(0, materials.MaterialCount).ToArray();
        var source = new FarSource(field, WorldLayout.Standard, materials, BlockLooks.FromColors(materials, colors).Appearance);
        var samples = new FarSamples();
        var tile = new FarTile(2, 1, 1) { Samples = samples, Mesh = new Nowhere() };
        var mesher = new FarTileMesher(WorldLayout.Standard);
        double sample = double.PositiveInfinity, write = sample;
        for (int i = 0; i < 300; i++)
        {
            long start = Stopwatch.GetTimestamp();
            samples.Fill(source, 256, 256, 8, static () => false);
            sample = Math.Min(sample, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            start = Stopwatch.GetTimestamp();
            mesher.Make(tile, samples, tile.Cut);
            write = Math.Min(write, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }

        Console.WriteLine($"one tile: {sample:f3} ms to sample on a worker, {write:f3} ms to make on a worker or in a hurry");

        // All of the main thread's own work at 100 m/s, with a chunk row that comes and goes.
        using var jobs = new JobScheduler(4);
        var near = new FakeNear();
        using var tiles = new FarTiles(static () => new Nowhere(), near, source, jobs, new FarTerrainOptions());
        double sum = 0, most = 0;
        int updates = 0;
        for (double x = 0; x < 2000; x += 100 / 60.0)
        {
            var focus = new Double3(x, 0, 0.3 * x);
            (int, int) chunk = ((int)Math.Floor(focus.X / 16), (int)Math.Floor(focus.Z / 16));
            if (near.CoverCenter != chunk || near.LoadRadius < 0)
            {
                near.Cover(chunk.Item1, chunk.Item2, 16);
            }

            long start = Stopwatch.GetTimestamp();
            tiles.Update(focus);
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            (sum, most) = x < 200 ? (0, 0) : (sum + ms, Math.Max(most, ms));
            updates += x < 200 ? 0 : 1;
            Thread.Sleep(2);
        }

        Console.WriteLine($"without GL at 100 m/s: {sum / updates:f3} ms per update, at most {most:f2} ms, {tiles.UploadCount} tiles made");
    }

    private sealed class Nowhere : IFarMesh
    {
        public void SetData(Double3 origin, double scale, ReadOnlySpan<byte> vertices)
        {
        }

        public void Dispose()
        {
        }
    }

    /// <summary>How much of a picture changes against the finest land.</summary>
    private static void Pictures()
    {
        const int W = 1280, H = 720;
        using IDesktopWindow window = Win32GameWindow.Create(new GameWindowOptions { Title = "RedStrata far bench", Width = W, Height = H, Hidden = true });
        var gl = new GlApi(window.GetProcAddress);
        var materials = new MaterialRegistry();
        WorldLayout layout = WorldLayout.Standard;
        GeneratedField field = GenerationGraph.Create(new HillsGenerator(), 7, layout, materials);
        using var jobs = new JobScheduler(JobScheduler.DefaultWorkerCount);
        var voxels = new VoxelWorld(layout, materials, field);
        using var columns = new ColumnStreamer(voxels, jobs, static (_, _) => true, 16);
        using var renderer = new VoxelRenderer(gl);
        int[] colors = new int[materials.MaterialCount];
        for (int i = 0; i < colors.Length; i++)
        {
            colors[i] = (i * 0x3F1D2B) & 0xFFFFFF;
        }

        using var view = new WorldView(renderer, columns, BlockLooks.FromColors(materials, colors));
        using var target = new RenderTarget(gl);
        Assert.True(target.Resize(W, H));
        var focus = new Double3(700, 0, 300);
        var reference = new List<byte[]>();
        foreach (double detail in new[] { 4, 2, 1.75, 1.5, 1.25, 1 })
        {
            using var far = new FarTerrain(gl, view, field, options: new FarTerrainOptions { Detail = detail, UploadBytes = int.MaxValue, UpdateMs = 1000 });
            long start = Stopwatch.GetTimestamp();
            double first = 0;
            while (!far.IsComplete)
            {
                far.Update(focus);
                Thread.Sleep(1);
                first = first == 0 && far.TileCount > 0 ? Stopwatch.GetElapsedTime(start).TotalSeconds : first;
            }

            Console.WriteLine($"detail {detail}: {far.TileCount} tiles, {far.MeshBytes / 1e6:f1} MB, {Stopwatch.GetElapsedTime(start).TotalSeconds:f2} s");
            int n = 0;
            foreach ((double height, double pitch, double yaw) in new[] { (60.0, -0.05, 0.0), (120, -0.2, 2), (400, -0.6, 4) })
            {
                var camera = new Camera(focus + new Double3(0, height, 0), yaw, pitch, Math.PI / 2.5, W, H);
                target.Begin();
                renderer.BeginFrame(camera, new RenderEnvironment(0.6f, 0.7f, 0.9f, 2000, 4000, 1));
                far.Draw(camera, new RenderEnvironment(0.6f, 0.7f, 0.9f, 2000, 4000, 1));
                target.End();
                byte[] pixels = Read(window, target);
                if (detail == 4)
                {
                    reference.Add(pixels);
                    continue;
                }

                int other = 0;
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    other += Math.Abs(pixels[i] - reference[n][i]) + Math.Abs(pixels[i + 1] - reference[n][i + 1]) + Math.Abs(pixels[i + 2] - reference[n][i + 2]) > 24 ? 1 : 0;
                }

                Console.WriteLine($"    from {height} m: {100.0 * other / (W * H):f2} % of the pixels differ");
                n++;
            }
        }
    }

    private static unsafe byte[] Read(IDesktopWindow window, RenderTarget target)
    {
        byte[] pixels = new byte[1280 * 720 * 4];
        ((delegate* unmanaged<uint, uint, void>)window.GetProcAddress("glBindTexture"))(0x0DE1, target.TextureHandle);
        fixed (byte* p = pixels)
        {
            ((delegate* unmanaged<uint, int, uint, uint, void*, void>)window.GetProcAddress("glGetTexImage"))(0x0DE1, 0, 0x1908, 0x1401, p);
        }

        return pixels;
    }

    private static void Run(double detail)
    {
        using IDesktopWindow window = Win32GameWindow.Create(new GameWindowOptions { Title = "RedStrata far bench", Width = 1280, Height = 720, Hidden = true });
        var gl = new GlApi(window.GetProcAddress);
        var materials = new MaterialRegistry();
        WorldLayout layout = WorldLayout.Standard;
        GeneratedField field = GenerationGraph.Create(new HillsGenerator(), 7, layout, materials);
        using var jobs = new JobScheduler(JobScheduler.DefaultWorkerCount);
        var voxels = new VoxelWorld(layout, materials, field);
        voxels.EnableTerrainCache(jobs, 4096);
        using var columns = new ColumnStreamer(voxels, jobs, static (_, _) => true, 16);
        using var renderer = new VoxelRenderer(gl);
        int[] colors = new int[materials.MaterialCount];
        for (int i = 0; i < colors.Length; i++)
        {
            colors[i] = (i * 0x3F1D2B) & 0xFFFFFF;
        }

        var eye = new Double3(0, 100, 0);
        columns.SetFocus([eye]);
        using var view = new WorldView(renderer, columns, BlockLooks.FromColors(materials, colors));
        using var far = new FarTerrain(gl, view, field, options: new FarTerrainOptions { Detail = detail });
        var environment = new RenderEnvironment(0.6f, 0.7f, 0.9f, 2000, 4000, 1);
        var update = new List<double>();
        var draw = new List<double>();
        var worst = new List<(double Ms, long Uploads)>();
        long start = Stopwatch.GetTimestamp();
        while (!far.IsComplete || !view.IsComplete)
        {
            Frame(0);
            Assert.True(Stopwatch.GetElapsedTime(start).TotalSeconds < 60, "not complete");
        }

        Console.WriteLine($"detail {detail}: complete after {Stopwatch.GetElapsedTime(start).TotalSeconds:f1} s, {far.TileCount} tiles, {far.MeshBytes / 1e6:f1} MB, {far.Tiles.UploadCount} uploads, by width: {string.Join(", ", far.Tiles.Shown.CountBy(t => t.Size).OrderBy(p => p.Key).Select(p => $"{p.Value} x {p.Key} m"))}");
        Show("loading", 0);
        foreach (double speed in new[] { 0.0, 10, 100 })
        {
            long bytes = far.Tiles.UploadedBytes, uploads = far.Tiles.UploadCount;
            for (int i = 0; i < 900; i++)
            {
                Frame(speed / 60);
            }

            Console.WriteLine($"  {speed} m/s: {(far.Tiles.UploadCount - uploads) / 15.0:f1} uploads and {(far.Tiles.UploadedBytes - bytes) / 15e6:f2} MB per second, {far.TileCount} tiles");
            Show($"{speed} m/s", speed);
        }

        void Frame(double step)
        {
            long frame = Stopwatch.GetTimestamp();
            eye += new Double3(step, 0, step * 0.3);
            columns.SetFocus([eye]);
            view.Update(eye);
            long at = Stopwatch.GetTimestamp();
            long uploads = far.Tiles.UploadCount;
            far.Update(eye);
            worst.Add((Stopwatch.GetElapsedTime(at).TotalMilliseconds, far.Tiles.UploadCount - uploads));
            update.Add(Stopwatch.GetElapsedTime(at).TotalMilliseconds);
            var camera = new Camera(eye, -Math.PI / 2, -0.2, Math.PI / 2.5, 1280, 720);
            renderer.BeginFrame(camera, environment);
            at = Stopwatch.GetTimestamp();
            far.Draw(camera, environment);
            draw.Add(Stopwatch.GetElapsedTime(at).TotalMilliseconds);
            renderer.Render(camera, environment, clear: false);
            window.SwapBuffers();
            double left = 16.6 - Stopwatch.GetElapsedTime(frame).TotalMilliseconds;
            Thread.Sleep((int)Math.Max(0, left));
        }

        void Show(string name, double speed)
        {
            Console.WriteLine($"    {name}: {update.Sum():f0} ms of updates, worst with uploads: {string.Join(", ", worst.OrderDescending().Take(6).Select(w => $"{w.Ms:f1} ms {w.Uploads}"))}");
            worst.Clear();
            foreach ((string what, List<double> times) in new[] { ("update", update), ("draw", draw) })
            {
                double[] sorted = times.Order().ToArray();
                Console.WriteLine($"    {what}: median {sorted[sorted.Length / 2]:f3}, 99% {sorted[(int)(sorted.Length * 0.99)]:f3}, max {sorted[^1]:f3} ms, {sorted.Length} frames");
                times.Clear();
            }
        }
    }
}
