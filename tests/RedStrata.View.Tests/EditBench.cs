using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using RedStrata.Core.Determinism;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Lighting;
using RedStrata.Meshing;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Render.GL;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.View.Tests;

/// <summary>What brushes of different sizes cost, from the edit to the picture, at 60 frames per second in a hidden window.</summary>
public sealed class EditBench
{
    [Test(Category = "bench")]
    public void Brushes()
    {
        using IDesktopWindow window = Win32GameWindow.Create(new GameWindowOptions { Title = "RedStrata edits", Width = 640, Height = 360, VSync = false, Hidden = true });
        var gl = new GlApi(window.GetProcAddress);
        var materials = new MaterialRegistry();
        MaterialId soil = materials.RegisterMaterial("t:soil", MaterialFlags.Solid | MaterialFlags.Layered);
        BlockLooks looks = BlockLooks.FromColors(materials, [0, 0x806040]);
        using var jobs = new JobScheduler(Math.Max(1, Environment.ProcessorCount - 2));
        var voxels = new VoxelWorld(new WorldLayout(-64, 128), materials, new Hills(soil));
        voxels.EnableTerrainCache(jobs, 4096);
        using var columns = new ColumnStreamer(voxels, jobs, static (_, _) => true, 20);
        using var renderer = new VoxelRenderer(gl);
        var eye = new Double3(8, 60, 8);
        columns.SetFocus([eye]);
        using var sink = new Counting(new RendererSink(renderer, looks));
        using var view = new WorldView(sink, columns, looks, new WorldViewOptions());
        while (!view.IsComplete)
        {
            view.Update(eye);
        }

        foreach (int size in new[] { 1, 7, 32, 64, 128, 256 })
        {
            var worst = new List<double>();
            var first = new List<int>();
            var last = new List<int>();
            int most = 0;
            for (int n = 0; n < 8; n++)
            {
                for (int i = 0; i < size * size; i++)
                {
                    voxels.SetSurface((i % size) - (size / 2) + 8, (i / size) - (size / 2) + 8, new Fixed(((20 - n) * 256) + 77), soil);
                }

                double slowest = 0;
                int frame = 0, shown = 0;
                do
                {
                    long start = Stopwatch.GetTimestamp();
                    sink.Sets = 0;
                    view.Update(eye);
                    slowest = Math.Max(slowest, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    frame++;
                    shown = shown == 0 && sink.Sets > 0 ? frame : shown;
                    most = Math.Max(most, sink.Sets);
                    renderer.Render(new Camera(eye, 0, -1, 1, 640, 360), new RenderEnvironment(0, 0, 0, 500, 900, 1));
                    window.SwapBuffers();
                    while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < 1000.0 / 60)
                    {
                        Thread.Sleep(1);
                    }
                }
                while (!view.IsComplete);
                worst.Add(slowest);
                first.Add(shown);
                last.Add(frame);
            }

            worst.Sort();
            first.Sort();
            last.Sort();
            Console.WriteLine($"brush {size,3} m: at most {most} sections in a frame, slowest update median {worst[4]:F2} max {worst[^1]:F2} ms, first shown after {first[4]} updates, all after {last[4]}");
        }
    }

    private sealed class Counting(ISectionSink inner) : ISectionSink
    {
        public int Sets { get; set; }

        public int ResetCount => inner.ResetCount;

        public void Set(SectionPos section, MeshBuffer mesh)
        {
            Sets++;
            inner.Set(section, mesh);
        }

        public void Remove(SectionPos section) => inner.Remove(section);

        public void Dispose() => inner.Dispose();
    }

    private sealed class Hills(MaterialId soil) : IBaseField
    {
        public GeneratorKey Key => new("test:brush", 1);

        public void SampleColumn(int x, int z, ref ColumnSample sample)
        {
            sample.Clear();
            sample.Surface = new Fixed((int)Math.Floor((25 + (Noise.Fbm2(3, x / 60.0, z / 60.0, octaves: 4) * 20)) * 256) & ~31);
        }

        public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample) =>
            y > sample.Surface.FloorCell || (y == sample.Surface.FloorCell && (byte)sample.Surface.Raw == 0) ? default : soil;

        public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => default;
    }
}
