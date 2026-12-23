using System;
using RedStrata.Core.Mathematics;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Real GL tests of the sky colours. The camera faces +Z, away from the sun and the moon.</summary>
public sealed unsafe class SkyGradientTests
{
    private const int Width = 320, Height = 240;
    private const double Fov = 1.2;

    private static readonly RenderEnvironment Env = new(0.6f, 0.8f, 1f, FogStart: 4, FogEnd: 8, Daylight: 1);
    private static readonly (int R, int G, int B) Horizon = (153, 204, 255), Zenith = (92, 147, 230);

    private sealed class Scene : IDisposable
    {
        private readonly IGameWindow _window = Win32GameWindow.Create(new GameWindowOptions { Title = "RedStrata GL test", Width = Width, Height = Height, Hidden = true });
        private readonly GlApi _gl;
        private readonly SkyRenderer _sky;
        private readonly GlTextureArray _atlas;

        public Scene()
        {
            _gl = new GlApi(_window.GetProcAddress);
            _sky = new SkyRenderer(_gl);
            _atlas = GlTextureArray.Create(_gl, 1, 1, 1, 1, [255, 0, 0, 255]);
            Voxels = new VoxelRenderer(_gl);
        }

        public VoxelRenderer Voxels { get; }

        public Camera Draw(double pitch, double yaw = 0)
        {
            var cam = new Camera(new Double3(8, 0, 0), yaw, pitch, Fov, Width, Height);
            Voxels.BeginFrame(cam, Env);
            _sky.Draw(cam, Env, 0, _atlas, 0, 0);
            return cam;
        }

        public (int R, int G, int B) Pixel(int x, int y)
        {
            byte* p = stackalloc byte[4];
            _gl.ReadPixels(x, y, 1, 1, GlConst.Rgba, GlConst.UnsignedByte, p);
            return (p[0], p[1], p[2]);
        }

        public void Dispose()
        {
            Assert.Equal(0u, _gl.GetError());
            Voxels.Dispose();
            _atlas.Dispose();
            _sky.Dispose();
            _window.Dispose();
        }
    }

    [Test(Category = "gl")]
    public void TheHorizonStaysInTheWorldWhenThePitchChanges()
    {
        using var s = new Scene();
        foreach (double pitch in new[] { -0.5, -0.2, 0, 0.2, 0.5 })
        {
            foreach (double yaw in new[] { 0, 0.4, Math.PI })
            {
                s.Draw(pitch, yaw);
                for (int y = 0; y < Height; y += 8)
                {
                    // Elevation of the pixel's centre in the middle column.
                    double elevation = pitch + Math.Atan((y + 0.5 - Height / 2.0) / (Height / 2.0) * Math.Tan(Fov / 2));
                    double h = Math.Max(Math.Sin(elevation), 0);
                    h = h * h * (3 - 2 * h);
                    (int r, int g, int b) = s.Pixel(Width / 2, y);
                    string where = $"pitch {pitch} yaw {yaw} y {y}";
                    Assert.Near(Horizon.R + (Zenith.R - Horizon.R) * h, r, 1.5, where);
                    Assert.Near(Horizon.G + (Zenith.G - Horizon.G) * h, g, 1.5, where);
                    Assert.Near(Horizon.B + (Zenith.B - Horizon.B) * h, b, 1.5, where);
                }
            }
        }
    }

    [Test(Category = "gl")]
    public void TheHorizonIsLevelAcrossTheScreen()
    {
        using var s = new Scene();
        s.Draw(0.3);
        int y = (int)(Height / 2.0 - Math.Tan(0.3) / Math.Tan(Fov / 2) * (Height / 2.0));
        foreach (int x in new[] { 0, Width / 2, Width - 1 })
        {
            Assert.Equal(Horizon, s.Pixel(x, y - 2));
            Assert.NotEqual(Horizon, s.Pixel(x, y + 60));
        }
    }

    [Test(Category = "gl")]
    public void StraightUpAndDownHaveNoBand()
    {
        using var s = new Scene();
        s.Draw(Math.PI / 2);
        (int r, int g, int b) = s.Pixel(Width / 2, Height / 2);
        Assert.True(Math.Abs(r - Zenith.R) <= 1 && Math.Abs(g - Zenith.G) <= 1 && Math.Abs(b - Zenith.B) <= 1, $"{r} {g} {b}");
        Assert.True(s.Pixel(Width / 2, 5).R > r && s.Pixel(Width / 2, Height - 5).R > r && s.Pixel(5, Height / 2).R > r);

        s.Draw(-Math.PI / 2);
        foreach ((int x, int y) in new[] { (0, 0), (Width / 2, Height / 2), (Width - 1, Height - 1) })
        {
            Assert.Equal(Horizon, s.Pixel(x, y));
        }
    }

    [Test(Category = "gl")]
    public void TerrainInFullFogDisappearsAtTheHorizon()
    {
        using var s = new Scene();

        // A wall facing -Z, 16 m away and up to eye height, beyond the end of the fog. Normal 5 is -Z.
        byte[] wall = [16, 0, 0, 0x85, 0, 0, 0, 0, 0, 0, 0, 0x85, 0, 0, 0, 0, 0, 16, 0, 0x85, 0, 0, 0, 0, 16, 16, 0, 0x85, 0, 0, 0, 0];
        s.Voxels.SetSection(0, -1, 1, wall, 4, default, 0);
        Camera cam = s.Draw(0);
        Assert.Equal(1, s.Voxels.Render(cam, Env, clear: false).Quads);
        for (int y = 0; y <= Height / 2; y++)
        {
            Assert.Equal(Horizon, s.Pixel(Width / 2, y), $"y {y}");
        }

        // Without the fog the same wall is there.
        RenderEnvironment clear = Env with { FogStart = 1000, FogEnd = 2000 };
        s.Voxels.Render(cam, clear);
        Assert.Equal((255, 255, 255), s.Pixel(Width / 2, Height / 2 - 20));
    }
}
