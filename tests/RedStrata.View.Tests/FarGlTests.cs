using System;
using System.Diagnostics;
using System.Linq;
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

/// <summary>Near land in red, far land in green and a blue sky in a small hidden window. Needs Windows and a graphics driver.</summary>
public sealed unsafe class FarGlTests
{
    private const int Size = 320;
    private const int Middle = 2_000_000 * 16; // far from the origin, where a float has steps of 2 m

    private enum Seen
    {
        Near,
        Far,
        Sky,
        Other,
    }

    [Test(Category = "gl")]
    public void FarLandIsAroundTheNearLand()
    {
        using IDesktopWindow window = Win32GameWindow.Create(new GameWindowOptions { Title = "RedStrata far test", Width = Size, Height = Size, Hidden = true });
        var gl = new GlApi(window.GetProcAddress);
        var getError = (delegate* unmanaged<uint>)window.GetProcAddress("glGetError");
        var materials = new MaterialRegistry();
        MaterialId red = materials.RegisterMaterial("t:red", MaterialFlags.Solid | MaterialFlags.Opaque);
        MaterialId green = materials.RegisterMaterial("t:green", MaterialFlags.Solid | MaterialFlags.Opaque);
        BlockLooks looks = BlockLooks.FromColors(materials, [0, 0xFF0000, 0x00FF00]);
        using var jobs = new JobScheduler(3);
        var voxels = new VoxelWorld(new WorldLayout(-32, 64), materials, new Plain(red));
        voxels.EnableTerrainCache(jobs);
        using var columns = new ColumnStreamer(voxels, jobs, static (_, _) => true, 3);
        using var renderer = new VoxelRenderer(gl);
        using var target = new RenderTarget(gl);
        Assert.True(target.Resize(Size, Size));
        var focus = new Double3(Middle + 8, 10, -Middle + 8);
        columns.SetFocus([focus]);
        using var view = new WorldView(renderer, columns, looks);
        var far = new FarTerrain(gl, view, new Plain(green));
        var environment = new RenderEnvironment(0, 0, 1, 1e6f, 2e6f, 1);

        // Far land alone, then with the near land in its place: 7 x 7 chunks.
        far.Update(focus);
        Complete(false);
        var above = new Camera(new Double3(focus.X, 170, focus.Z), 0, -Math.PI / 2, Math.PI / 2, Size, Size);
        Assert.True(Picture(above).All(s => s == Seen.Far));
        Complete(true);
        CheckSquare(Picture(above), Size / 2.0 / 160);
        CheckSquare(Picture(above with { OrthoHeight = 400 }), Size / 400.0);

        // The land reaches to the horizon, and the hill in the near land hides a part of it.
        var ahead = new Camera(new Double3(focus.X, 40, focus.Z), 0, 0, Math.PI / 3, Size, Size);
        Seen[] horizon = Picture(ahead);
        Assert.Equal(0, horizon.Skip(Size * (Size / 2 + 8)).Count(s => s == Seen.Sky), "sky under the horizon");
        Assert.True(horizon.Take(Size * (Size / 2 - 40)).All(s => s == Seen.Sky), "land in the sky");
        Assert.Equal(0, horizon.Count(s => s == Seen.Other));

        // Without its hill the near land is lower than the far land there says.
        var low = new Camera(new Double3(focus.X - 30, 14, focus.Z), -Math.PI / 2, 0, Math.PI / 3, Size, Size);
        var back = low with { Yaw = Math.PI / 2 };
        Seen[] hill = Picture(low), other = Picture(back);
        Assert.True(Math.Max(Peak(hill), Peak(other)) > 40, "no hill in the picture");
        for (int x = 20; x < 40; x++)
        {
            for (int z = -10; z < 10; z++)
            {
                voxels.SetColumn(Middle + 8 + x, -Middle + 8 + z, [TerrainSpan.Make(-32, 1, red, default)]);
            }
        }

        Complete(true);
        hill = Picture(low);
        other = Picture(back);
        Assert.True(Math.Max(Peak(hill), Peak(other)) < 8, "the far hill is still there");

        // The same in a parallel view, where the depth decides: only near land from an eye beside the place of the hill, 40 m wide.
        var parallel = new Camera(new Double3(focus.X, 40, focus.Z), Math.PI / 2, -Math.PI / 4, 1, Size, Size) { OrthoHeight = 30 };
        Assert.True(Picture(parallel).All(s => s == Seen.Near) && Picture(parallel with { Yaw = -Math.PI / 2 }).All(s => s == Seen.Near));

        // The far distance of the camera ends the land there, unless it is that of the far land.
        var wide = new Camera(new Double3(focus.X, 1000, focus.Z), 0, -0.5, 1, Size, Size) { OrthoHeight = 1000 };
        Assert.True(Picture(wide).Any(s => s == Seen.Sky));
        Assert.Equal(0, Picture(wide with { Far = far.FarDistance(wide.Eye) }).Count(s => s is Seen.Sky or Seen.Other));

        // A lost context needs nothing from the game.
        Seen[] before = Picture(above);
        gl.RestoreResources();
        far.Update(focus);
        Assert.True(Picture(above).All(s => s is Seen.Far or Seen.Near));
        view.Update(focus);
        far.Update(focus);
        Assert.Equal(0, Picture(above).Count(s => s is Seen.Sky or Seen.Other), "no hole while the near land is built again");
        Complete(true);
        Assert.True(Picture(above).AsSpan().SequenceEqual(before));

        far.Dispose();
        far.Dispose();
        Assert.True(Picture(above, draw: false).Any(s => s == Seen.Sky));
        Assert.Equal(0u, getError());

        void Complete(bool near)
        {
            long start = Stopwatch.GetTimestamp();
            do
            {
                if (near)
                {
                    view.Update(focus);
                }

                far.Update(focus);
                Assert.True(Stopwatch.GetElapsedTime(start).TotalSeconds < 30, "not complete");
            }
            while (!far.IsComplete || (near && !view.IsComplete));
        }

        // From straight above, with a number of pixels per metre at the height of the land.
        void CheckSquare(Seen[] picture, double pixels)
        {
            int wrong = 0;
            for (int i = 0; i < picture.Length; i++)
            {
                double x = Math.Abs((i % Size) + 0.5 - (Size / 2.0)) / pixels, z = Math.Abs((i / Size) + 0.5 - (Size / 2.0)) / pixels;
                double edge = Math.Max(x, z) - 56;
                Seen expected = edge > 0 ? Seen.Far : Seen.Near;
                Assert.True(picture[i] is Seen.Near or Seen.Far, $"{picture[i]} at {i % Size}, {i / Size}");
                wrong += Math.Abs(edge) > 3 && picture[i] != expected ? 1 : 0;
            }

            Assert.InRange(wrong, 0, 40); // the hill leans over the edge
        }

        // Rows above the middle of the picture where any land is.
        static int Peak(Seen[] picture) => (Size / 2) - Enumerable.Range(0, Size).First(y => picture.AsSpan(y * Size, Size).IndexOfAnyExcept(Seen.Sky) >= 0);

        // Rows from the top to the bottom.
        Seen[] Picture(Camera camera, bool draw = true)
        {
            target.Begin();
            renderer.BeginFrame(camera, environment);
            if (draw)
            {
                far.Draw(camera, environment);
            }

            renderer.Render(camera, environment, clear: false);
            target.End();
            Assert.Equal(0u, getError());
            byte[] pixels = new byte[Size * Size * 4];
            ((delegate* unmanaged<uint, uint, void>)window.GetProcAddress("glBindTexture"))(0x0DE1, target.TextureHandle);
            fixed (byte* p = pixels)
            {
                ((delegate* unmanaged<uint, int, uint, uint, void*, void>)window.GetProcAddress("glGetTexImage"))(0x0DE1, 0, 0x1908, 0x1401, p);
            }

            var seen = new Seen[Size * Size];
            for (int i = 0; i < seen.Length; i++)
            {
                int at = (((Size - 1 - (i / Size)) * Size) + (i % Size)) * 4;
                (byte r, byte g, byte b) = (pixels[at], pixels[at + 1], pixels[at + 2]);
                seen[i] = b == 255 && r + g == 0 ? Seen.Sky : r > 40 && g + b < 8 ? Seen.Near : g > 40 && r + b < 8 ? Seen.Far : Seen.Other;
            }

            return seen;
        }
    }

    /// <summary>Flat land with waves of 2 m, and a hill 28 m to the +X side of the middle.</summary>
    private sealed class Plain(MaterialId material) : IBaseField
    {
        public GeneratorKey Key => new("test:plain", 1);

        public void SampleColumn(int x, int z, ref ColumnSample sample)
        {
            sample.Clear();
            double dx = x - (Middle + 38.0), dz = z - (-Middle + 8.0);
            int hill = (int)Math.Max(0, 40 - (4 * Math.Sqrt((dx * dx) + (dz * dz))));
            sample.Surface = Fixed.FromCells(8 + (((x >> 4) + (z >> 5)) & 1) + hill);
        }

        public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample) => y < sample.Surface.FloorCell ? material : default;

        public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => default;
    }
}
