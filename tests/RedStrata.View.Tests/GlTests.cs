using System;
using System.Diagnostics;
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

/// <summary>The real renderer in a small hidden window. Needs Windows and a graphics driver.</summary>
public sealed unsafe class GlTests
{
    private const int Size = 320;
    private const int Colors = 255;

    [Test(Category = "gl")]
    public void ColouredWorldIsOnTheScreen()
    {
        using IDesktopWindow window = Win32GameWindow.Create(new GameWindowOptions { Title = "RedStrata view test", Width = Size, Height = Size, Hidden = true });
        var gl = new GlApi(window.GetProcAddress);
        var getError = (delegate* unmanaged<uint>)window.GetProcAddress("glGetError");

        // A flat world where the ground of each chunk has 255 colours, one per cell. Every other one is land with steps.
        var materials = new MaterialRegistry();
        int[] colors = new int[Colors + 1];
        for (int i = 1; i <= Colors; i++)
        {
            materials.RegisterMaterial("t:m" + i, MaterialFlags.Solid | (IsLand(i) ? MaterialFlags.Layered : MaterialFlags.Opaque));
            colors[i] = (i << 16) | ((i * 37 & 255) << 8) | (255 - i);
        }

        using var jobs = new JobScheduler(2);
        var voxels = new VoxelWorld(new WorldLayout(-16, 16), ViewStage.WithRemovedContent(materials), new Tiles());
        voxels.EnableTerrainCache(jobs);
        using var columns = new ColumnStreamer(voxels, jobs, static (_, _) => true, 2);
        using var renderer = new VoxelRenderer(gl);
        using var target = new RenderTarget(gl);
        Assert.True(target.Resize(Size, Size));

        var eye = new Double3(8, 12, 8);
        columns.SetFocus([eye]);
        var camera = new Camera(eye, 0, -Math.PI / 2, Math.PI / 2, Size, Size);
        var environment = new RenderEnvironment(1, 0, 1, 1000, 2000, 1);
        byte[] before;
        BlockLooks looks = BlockLooks.FromColors(materials, colors);
        using (var view = new WorldView(renderer, columns, looks))
        {
            Complete(view);
            before = Picture();
            for (int z = 0; z < 16; z++)
            {
                for (int x = 0; x < 16; x++)
                {
                    AssertPixel(before, x, 0, z, colors[Tiles.MaterialOf(x, z)]);
                }
            }

            gl.RestoreResources();
            Assert.Equal(0, renderer.SectionCount);
            Complete(view);
            Assert.True(Picture().AsSpan().SequenceEqual(before), "the same picture after a lost context");

            voxels.Fill(new Int3(4, 0, 9), new MaterialId(200));
            voxels.Fill(new Int3(11, 0, 9), new MaterialId(Colors + 1));
            Complete(view);
            AssertPixel(Picture(), 4, 1, 9, colors[200]);
            AssertPixel(Picture(), 11, 1, 9, BlockLooks.PlaceholderColor); // the material that the game has removed

            // Land is higher by a part of a cell, in the picture as in the world.
            voxels.SetSurface(13, 3, new Fixed(192), new MaterialId(201));
            Complete(view);
            AssertPixel(Picture(), 13, 0.75, 3, colors[201]);

            // A material of the game reads the colours of the looks, here with red and blue the other way round.
            using GlTextureArray texture = looks.CreateColorTexture(gl);
            using var material = new SurfaceMaterial(gl, "swapped",
                "void surface(in SurfaceIn s, inout SurfaceOut o) { o.color = texture(uTex0, vec3(0.5, 0.5, float(s.layer))).bgr; }", true, texture);
            renderer.SurfaceMaterial = material;
            AssertPixel(Picture(), 13, 0.75, 3, ((colors[201] & 255) << 16) | (colors[201] & 0xFF00) | (colors[201] >> 16));
            AssertPixel(Picture(), 4, 1, 9, colors[200]); // a cube
            renderer.SurfaceMaterial = null;
            voxels.RevertColumn(13, 3);
            Assert.True(renderer.SectionCount > 0);
        }

        Assert.Equal(0, renderer.SectionCount);
        AssertPixel(Picture(), 8, 0, 8, 0xFF00FF); // only sky

        // The world and the renderer serve a second view.
        voxels.Excavate(new Int3(4, 0, 9));
        voxels.Excavate(new Int3(11, 0, 9));
        using (var view = new WorldView(renderer, columns, BlockLooks.FromColors(materials, colors)))
        {
            Complete(view);
            Assert.True(Picture().AsSpan().SequenceEqual(before));
        }

        Assert.Equal(0u, getError());

        void Complete(WorldView view)
        {
            long start = Stopwatch.GetTimestamp();
            do
            {
                view.Update(eye);
                Assert.True(Stopwatch.GetElapsedTime(start).TotalSeconds < 20, "not complete");
            }
            while (!view.IsComplete);
        }

        byte[] Picture()
        {
            target.Begin();
            renderer.Render(camera, environment);
            target.End();
            Assert.Equal(0u, getError());
            byte[] pixels = new byte[Size * Size * 4];
            ((delegate* unmanaged<uint, uint, void>)window.GetProcAddress("glBindTexture"))(0x0DE1, target.TextureHandle);
            fixed (byte* p = pixels)
            {
                ((delegate* unmanaged<uint, int, uint, uint, void*, void>)window.GetProcAddress("glGetTexImage"))(0x0DE1, 0, 0x1908, 0x1401, p);
            }

            return pixels;
        }

        // Straight down with a field of view of 90 degrees: the top of the picture is +Z, the left is +X.
        void AssertPixel(byte[] pixels, int x, double top, int z, int rgb)
        {
            double scale = Size / 2.0 / (eye.Y - top);
            int px = (int)((Size / 2.0) - ((x + 0.5 - eye.X) * scale)), py = (int)((Size / 2.0) + ((z + 0.5 - eye.Z) * scale));
            ReadOnlySpan<byte> pixel = pixels.AsSpan(((py * Size) + px) * 4, 4);
            int found = (pixel[0] << 16) | (pixel[1] << 8) | pixel[2];
            Assert.True(Math.Abs(pixel[0] - (rgb >> 16)) <= 1 && Math.Abs(pixel[1] - ((rgb >> 8) & 255)) <= 1 && Math.Abs(pixel[2] - (rgb & 255)) <= 1,
                $"cell {x}, {z}: expected {rgb:X6}, found {found:X6}");
        }
    }

    private static bool IsLand(int material) => (material & 1) != 0;

    private sealed class Tiles : IBaseField
    {
        public GeneratorKey Key => new("test:tiles", 1);

        public static int MaterialOf(int x, int z) => 1 + ((((z & 15) * 16) + (x & 15)) % Colors);

        public void SampleColumn(int x, int z, ref ColumnSample sample) => sample.Clear();

        public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample) => y < 0 ? new MaterialId((ushort)MaterialOf(x, z)) : default;

        public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => default;
    }
}
