using System;
using RedStrata.Core.Mathematics;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>
/// Real GL tests of a whole frame. The eye looks along +X, straight at the wall of a section whose top edge is at eye height: the wall fills
/// the lower half of the picture. The sun rises at the centre, so the wall hides its lower half.
/// </summary>
public sealed unsafe class PassOrderTests
{
    private const int Size = 200;
    private const ushort Sun = 0, Moon = 1, Box = 1;

    private static readonly Camera Eye = new(new Double3(-8, 16, 8), Math.PI / 2, 0, Math.PI / 2, Size, Size);
    private static readonly RenderEnvironment Env = new(0f, 0f, 0.4f, FogStart: 1000, FogEnd: 2000, Daylight: 1);

    private static readonly CuboidModel Cube = new([
        new CuboidPart(16, 16, 16, 0, 0, 0, -8, 0, -8, new CuboidFaceLayers(Box, Box, Box, Box, Box, Box), -1)]);

    /// <summary>In front of the sky, right of the centre.</summary>
    private static readonly CuboidPose InFront = new(-4, 17, 10, 0, 1, 1, 0);

    /// <summary>Behind the wall.</summary>
    private static readonly CuboidPose Behind = new(4, 14, 6, 0, 1, 1, 0);

    private sealed class Scene : IDisposable
    {
        private readonly IGameWindow _window = Win32GameWindow.Create(new GameWindowOptions { Title = "RedStrata GL test", Width = Size, Height = Size, Hidden = true });

        public Scene()
        {
            Assert.Equal($"{Size} {Size}", $"{_window.Width} {_window.Height}");
            Gl = new GlApi(_window.GetProcAddress);
            Voxels = new VoxelRenderer(Gl);
            Sky = new SkyRenderer(Gl);
            Entities = new EntityRenderer(Gl);
            Hud = new HudRenderer(Gl);
            Atlas = new GlTextureArray(Gl, 1, 1, 2, 1);
            Atlas.Upload(Sun, 0, [255, 0, 0, 255]);
            Atlas.Upload(Moon, 0, [0, 255, 0, 255]);

            // White, because there is no texture and the vertices are emissive (bit 7). Normal 1 is -X.
            byte[] wall = [0, 0, 0, 0x81, 0, 0, 0, 0, 0, 0, 16, 0x81, 0, 0, 0, 0, 0, 16, 16, 0x81, 0, 0, 0, 0, 0, 16, 0, 0x81, 0, 0, 0, 0];
            Voxels.SetSection(0, 0, 0, wall, 4, default, 0);
        }

        public GlApi Gl { get; }

        public VoxelRenderer Voxels { get; }

        public SkyRenderer Sky { get; }

        public EntityRenderer Entities { get; }

        public HudRenderer Hud { get; }

        public GlTextureArray Atlas { get; }

        public void DrawSky() => Sky.Draw(Eye, Env, 0, Atlas, Sun, Moon);

        public void DrawEntities()
        {
            Entities.Begin(Eye, Env, Atlas);
            Entities.Draw(Cube, InFront, default);
            Entities.Draw(Cube, Behind, default);
            Entities.End();
        }

        /// <summary>Red, green and blue of the bound framebuffer; y counts from the bottom.</summary>
        public (int R, int G, int B) Pixel(int x, int y)
        {
            byte* p = stackalloc byte[4];
            Gl.ReadPixels(x, y, 1, 1, GlConst.Rgba, GlConst.UnsignedByte, p);
            return (p[0], p[1], p[2]);
        }

        public float Depth(int x, int y)
        {
            float depth = -1;
            Gl.ReadPixels(x, y, 1, 1, 0x1902, GlConst.Float, &depth); // GL_DEPTH_COMPONENT
            return depth;
        }

        public void CheckWall()
        {
            foreach ((int x, int y) in new[] { (100, 93), (84, 87), (10, 10), (190, 90) })
            {
                Assert.Equal((255, 255, 255), Pixel(x, y), $"wall at {x},{y}");
            }
        }

        /// <summary>The gradient is darker high up than the clear colour. The sun stands on the horizon.</summary>
        public void CheckSky()
        {
            Assert.InRange(Pixel(30, 198).B, 90, 99);
            Assert.Equal((255, 0, 0), Pixel(100, 107));
        }

        public void CheckBoxInFront()
        {
            (int r, int g, int b) = Pixel(155, 140);
            Assert.True(g > 80 && r < 20 && b < 20, $"box {r} {g} {b}");
        }

        /// <summary>The state between passes: depth test and writes on, culling on, blending off.</summary>
        public void CheckState(string after)
        {
            int depthWrites;
            Gl.GetIntegerv(0x0B72, &depthWrites); // GL_DEPTH_WRITEMASK
            Assert.Equal("1 1 1 0", $"{Gl.IsEnabled(GlConst.DepthTest)} {depthWrites} {Gl.IsEnabled(GlConst.CullFace)} {Gl.IsEnabled(GlConst.Blend)}", after);
        }

        public void Dispose()
        {
            Atlas.Dispose();
            Hud.Dispose();
            Entities.Dispose();
            Sky.Dispose();
            Voxels.Dispose();
            _window.Dispose();
        }
    }

    [Test(Category = "gl")]
    public void SkyTerrainEntitiesOutlineAndHudInOneFrame()
    {
        using var s = new Scene();
        for (int frame = 0; frame < 2; frame++) // The second one starts with the state the HUD leaves.
        {
            DrawFrame(s);
        }

        Assert.Equal(0u, s.Gl.GetError());
    }

    [Test(Category = "gl")]
    public void ABoundRenderTargetGetsTheWholeFrame()
    {
        using var s = new Scene();
        using var target = new RenderTarget(s.Gl);
        Assert.True(target.Resize(Size, Size));
        s.Gl.ClearColor(1, 0, 1, 1);
        s.Gl.Clear(GlConst.ColorBufferBit);
        target.Begin();
        DrawFrame(s);
        target.End();
        Assert.Equal((255, 0, 255), s.Pixel(100, 50));
        Assert.Equal((255, 0, 255), s.Pixel(100, 150));
        Assert.Equal(0u, s.Gl.GetError());
    }

    [Test(Category = "gl")]
    public void RenderClearsUnlessToldNotTo()
    {
        using var s = new Scene();
        s.Voxels.BeginFrame(Eye, Env);
        s.DrawSky();
        s.DrawEntities();
        s.Gl.DepthMask(0); // Left over from some pass. The depth must be cleared anyway.
        s.Voxels.Render(Eye, Env);
        s.CheckWall();
        foreach ((int x, int y) in new[] { (30, 115), (100, 107), (155, 140) })
        {
            Assert.Equal((0, 0, 102), s.Pixel(x, y), $"{x},{y}");
            Assert.Equal(1f, s.Depth(x, y), $"{x},{y}");
        }

        Assert.Equal(0u, s.Gl.GetError());
    }

    [Test(Category = "gl")]
    public void WhatIsDrawnBeforeTheTerrainKeepsItsDepth()
    {
        using var s = new Scene();
        s.Voxels.BeginFrame(Eye, Env);
        s.CheckState("BeginFrame");
        s.DrawEntities();
        Assert.True(s.Pixel(84, 87).G > 80 && s.Pixel(84, 87).R < 20); // Not hidden yet.
        float before = s.Depth(155, 140);
        s.Voxels.Render(Eye, Env, clear: false);
        s.CheckWall();
        s.CheckBoxInFront();
        Assert.True(before < 1);
        Assert.Equal(before, s.Depth(155, 140));
        Assert.Equal((0, 0, 102), s.Pixel(30, 115));
        Assert.Equal(0u, s.Gl.GetError());
    }

    private static void DrawFrame(Scene s)
    {
        s.Voxels.BeginFrame(Eye, Env);
        s.DrawSky();
        s.CheckState("sky");
        Assert.Equal(1f, s.Depth(100, 107));
        s.Voxels.Render(Eye, Env, clear: false);
        s.CheckState("terrain");
        s.DrawEntities();
        s.CheckState("entities");
        s.Voxels.DrawBlockOutline(Eye, -1, 12, 11);
        s.Hud.Begin(Size, Size);
        s.Hud.DrawRect(0, 0, 10, 10, 1, 0, 1, 1);
        s.Hud.End();

        s.CheckSky();
        s.CheckWall();
        s.CheckBoxInFront();
        Assert.Equal((255, 0, 255), s.Pixel(5, Size - 6));
        int dark = 0;
        for (int y = 38; y < 62; y++)
        {
            for (int x = 138; x < 162; x++)
            {
                dark += s.Pixel(x, y) is { R: < 40, G: < 40, B: < 40 } ? 1 : 0;
            }
        }

        Assert.True(dark > 20, $"outline pixels {dark}");
    }
}
