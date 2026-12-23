using System;
using System.Diagnostics;
using RedStrata.Core.Determinism;
using RedStrata.Core.Jobs;
using RedStrata.Core.Mathematics;
using RedStrata.Lighting;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Render.GL;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.View.Tests;

/// <summary>Counts pixels where the sky shows through closed land, for many cameras. Needs Windows and a graphics driver.</summary>
public sealed unsafe class CrackTests
{
    private const int Width = 1200, Height = 900;

    [Test(Category = "gl")]
    public void NoSkyShowsBetweenTheFacesOfLand()
    {
        foreach (string world in new[] { "flat", "hills", "steps", "cubes", "slopes", "cliffs" })
        {
            // From high above a side is so narrow that its overlap is less than the graphics card can tell apart.
            int[] sky = SkyPixels(world, 100);
            // Cliffs have a hundred times more of them.
            (int parallel, int above) = world == "cliffs" ? (5, 120) : (0, 5);
            Assert.True(sky[0] == 0 && sky[1] <= parallel && sky[2] <= above, $"{world}: {sky[0]}, {sky[1]} and {sky[2]} pixels");
        }
    }

    /// <summary>In pictures from close, in parallel views, and in those from far above.</summary>
    private static int[] SkyPixels(string world, int pictures)
    {
        using IDesktopWindow window = Win32GameWindow.Create(new GameWindowOptions { Title = "RedStrata cracks", Width = 320, Height = 320, Hidden = true });
        var gl = new GlApi(window.GetProcAddress);
        var materials = new MaterialRegistry();
        var ids = new MaterialId[6];
        int[] colors = new int[ids.Length + 1];
        for (int i = 0; i < ids.Length; i++)
        {
            ids[i] = materials.RegisterMaterial("t:m" + i, MaterialFlags.Solid | world switch
            {
                "cubes" => MaterialFlags.Opaque,
                "slopes" => MaterialFlags.Layered | MaterialFlags.Smooth,
                "cliffs" => MaterialFlags.Layered | (i % 2 == 0 ? MaterialFlags.Smooth : MaterialFlags.None),
                _ => MaterialFlags.Layered,
            });
            colors[ids[i].Value] = 0x406020 + (i * 0x181008);
        }

        using var jobs = new JobScheduler(4);
        var voxels = new VoxelWorld(new WorldLayout(-32, 64), materials, new Land(world, ids));
        voxels.EnableTerrainCache(jobs);
        using var columns = new ColumnStreamer(voxels, jobs, static (_, _) => true, 10);
        using var renderer = new VoxelRenderer(gl);
        using var target = new RenderTarget(gl);
        Assert.True(target.Resize(Width, Height));
        var middle = new Double3(8, 30, 8);
        columns.SetFocus([middle]);
        using var view = new WorldView(renderer, columns, BlockLooks.FromColors(materials, colors));
        long start = Stopwatch.GetTimestamp();
        while (!view.IsComplete)
        {
            view.Update(middle);
            Assert.True(Stopwatch.GetElapsedTime(start).TotalSeconds < 60, "not complete");
        }

        var environment = new RenderEnvironment(1, 0, 1, 100_000, 200_000, 1);
        var random = new Random(5);
        byte[] pixels = new byte[Width * Height * 4];
        int[] sky = new int[3];
        for (int n = 0; n < pictures; n++)
        {
            // From close, from far with a small angle, and in parallel; always with land in the whole picture.
            var at = new Double3(random.NextDouble() * 40, 20 + (random.NextDouble() * 25), random.NextDouble() * 40);
            var camera = new Camera(at, random.NextDouble() * 6.28, -0.8 - (random.NextDouble() * 0.7), 0.8, Width, Height);
            camera = (n % 4) switch
            {
                1 => camera with { Eye = at + new Double3(0, 330, 0), Pitch = -Math.PI / 2, FovYRadians = 0.3, Far = 1000 },
                2 => camera with { Eye = at + new Double3(0, 60, 0), Pitch = -1.2, OrthoHeight = 60, Far = 1000 },
                _ => camera,
            };
            target.Begin();
            renderer.Render(camera, environment);
            target.End();
            ((delegate* unmanaged<uint, uint, void>)window.GetProcAddress("glBindTexture"))(0x0DE1, target.TextureHandle);
            fixed (byte* p = pixels)
            {
                ((delegate* unmanaged<uint, int, uint, uint, void*, void>)window.GetProcAddress("glGetTexImage"))(0x0DE1, 0, 0x1908, 0x1401, p);
            }

            for (int i = 0; i < pixels.Length; i += 4)
            {
                sky[(n % 4) switch { 1 => 2, 2 => 1, _ => 0 }] += pixels[i] > 250 && pixels[i + 1] < 5 && pixels[i + 2] > 250 ? 1 : 0;
            }
        }

        return sky;
    }

    private sealed class Land(string world, MaterialId[] ids) : IBaseField
    {
        public GeneratorKey Key => new("test:cracks", 1);

        public void SampleColumn(int x, int z, ref ColumnSample sample)
        {
            sample.Clear();
            int units = world == "flat" ? 0 : (int)Math.Floor((5 + (Noise.Fbm2(3, x / 40.0, z / 40.0, octaves: 3) * 12)) * 256);
            if (world == "cliffs")
            {
                units += (int)(Noise.Fbm2(5, x / 5.0, z / 5.0, octaves: 2) * 1200);
            }

            sample.Surface = new Fixed(world switch { "hills" => units & ~31, "slopes" or "cliffs" => units, _ => units & ~255 });
        }

        public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample) =>
            y > sample.Surface.FloorCell || (y == sample.Surface.FloorCell && (byte)sample.Surface.Raw == 0) ? default
            : ids[((int)(Noise.Fbm2(9, x / 6.0, z / 6.0, octaves: 2) * 6) + y + 600) % ids.Length];

        public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => default;
    }
}
