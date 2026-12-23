using System;
using RedStrata.Core.Mathematics;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Testing;

namespace RedStrata.Render.GL.Tests;

/// <summary>Everything the module draws, on a real desktop or ES context, and again after that context is replaced by a new one.</summary>
public sealed unsafe class ContextTests
{
    private const int Size = 200;
    private const ushort Sun = 0, Moon = 1, Box = 1;

    private static readonly Camera Eye = new(new Double3(-8, 16, 8), Math.PI / 2, 0, Math.PI / 2, Size, Size);
    private static readonly RenderEnvironment Env = new(0f, 0f, 0.4f, FogStart: 1000, FogEnd: 2000, Daylight: 1);

    private static readonly CuboidModel Cube = new([
        new CuboidPart(16, 16, 16, 0, 0, 0, -8, 0, -8, new CuboidFaceLayers(Box, Box, Box, Box, Box, Box), -1)]);

    private static readonly CuboidPose InFront = new(-4, 17, 10, 0, 1, 1, 0);

    /// <summary>White emissive wall (bit 7) facing -X; vertex layer 0.</summary>
    private static readonly byte[] Wall =
        [0, 0, 0, 0x81, 0, 0, 0, 0, 0, 0, 16, 0x81, 0, 0, 0, 0, 0, 16, 16, 0x81, 0, 0, 0, 0, 0, 16, 0, 0x81, 0, 0, 0, 0];

    private sealed class Scene : IDisposable
    {
        private readonly GraphicsProfile _profile;
        private readonly HudTextTests.FakeFonts _fonts = new();
        private IGameWindow _window;

        public Scene(GraphicsProfile profile, IGameWindow window)
        {
            _profile = profile;
            _window = window;
            Gl = new GlApi(name => _window.GetProcAddress(name));
            Voxels = new VoxelRenderer(Gl);
            Sky = new SkyRenderer(Gl);
            Entities = new EntityRenderer(Gl);
            Hud = new HudRenderer(Gl);
            Target = new RenderTarget(Gl);
            Smoothed = new RenderTarget(Gl, samples: 4);
            Assert.True(Target.Resize(Size, Size));
            Assert.True(Smoothed.Resize(Size, Size));

            // Checkerboards large enough to be sampled from the generated mips.
            byte[] pixels = new byte[2 * 64 * 64 * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                int texel = i / 4;
                bool odd = (((texel % 64) ^ (texel / 64 % 64)) & 4) != 0;
                pixels[i + (texel < 64 * 64 ? 0 : 1)] = odd ? (byte)255 : (byte)160;
                pixels[i + 3] = 255;
            }

            Atlas = GlTextureArray.Create(Gl, 64, 64, 2, 1, pixels);
            Voxels.SetTextures(Atlas);
            Hud.SetSprites(Atlas);
            Hud.SetFont(_fonts, "Test");
            Upload();
        }

        public GlApi Gl { get; }

        public VoxelRenderer Voxels { get; }

        public SkyRenderer Sky { get; }

        public EntityRenderer Entities { get; }

        public HudRenderer Hud { get; }

        public RenderTarget Target { get; }

        public RenderTarget Smoothed { get; }

        public GlTextureArray Atlas { get; }

        public int Rasterized => _fonts.Rasterized;

        public void Upload() => Voxels.SetSection(0, 0, 0, Wall, 4, default, 0);

        /// <summary>Replaces the window and its context with new ones, as after a loss of the graphics device.</summary>
        public void Recreate()
        {
            _window.Dispose();
            _window = Open(_profile);
            Gl.RestoreResources();
        }

        /// <summary>Draws into both targets and the window; returns the pixels of the first target and of the window.</summary>
        public (byte[] Target, byte[] Window) Picture()
        {
            Target.Begin();
            Draw();
            byte[] target = Read();
            Target.End();
            Check("render target");

            Smoothed.Begin();
            Draw();
            Smoothed.End();
            Check("multisampled target");

            Draw();
            byte[] window = Read();
            Gl.InvalidateDepth();
            Check("window");
            return (target, window);
        }

        private void Draw()
        {
            Voxels.BeginFrame(Eye, Env);
            Sky.Draw(Eye, Env, 0, Atlas, Sun, Moon);
            Check("sky");
            Voxels.Render(Eye, Env, clear: false);
            Check("terrain");
            Entities.Begin(Eye, Env, Atlas);
            Entities.Draw(Cube, InFront, default);
            Entities.End();
            Check("entities");
            Voxels.DrawBlockOutline(Eye, -1, 12, 11);
            Voxels.DrawBlockOverlay(Eye, -1, 12, 4, Box, 0.7f);
            Check("outline and overlay");
            Hud.Begin(Size, Size);
            Hud.DrawRect(0, 0, 10, 10, 1, 0, 1, 1);
            Hud.DrawSprite(Box, 20, 0, 32, 32, 1, 1, 1, 1);
            Hud.DrawNineSlice(Sun, 60, 0, 60, 30, 8, 1, 1, 1, 0.8f);
            Hud.DrawText("Blocky", 2, 40, 2, 1, 1, 1, 1);
            Hud.DrawText("Smooth", 2, 70, 24, 0xffffffff, false);
            Hud.End();
            Check("HUD");
        }

        private void Check(string after) => Assert.Equal(0u, Gl.GetError(), after);

        private byte[] Read()
        {
            byte[] pixels = new byte[Size * Size * 4];
            fixed (byte* p = pixels)
            {
                Gl.ReadPixels(0, 0, Size, Size, GlConst.Rgba, GlConst.UnsignedByte, p);
            }

            return pixels;
        }

        public void Dispose()
        {
            Atlas.Dispose();
            Smoothed.Dispose();
            Target.Dispose();
            Hud.Dispose();
            Entities.Dispose();
            Sky.Dispose();
            Voxels.Dispose();
            _window.Dispose();
        }
    }

    [Test(Category = "gl")]
    public void ANewDesktopContextGivesTheSamePicture() => DrawsTheSameAfterANewContext(GraphicsProfile.Desktop33);

    [Test(Category = "gl")]
    public void AnEsContextDrawsEverythingAndSurvivesANewContext() => DrawsTheSameAfterANewContext(GraphicsProfile.Es30);

    private static IGameWindow Open(GraphicsProfile profile) => Win32GameWindow.Create(
        new GameWindowOptions { Title = "RedStrata GL test", Width = Size, Height = Size, Hidden = true, Profile = profile });

    private static void DrawsTheSameAfterANewContext(GraphicsProfile profile)
    {
        IGameWindow window;
        try
        {
            window = Open(profile);
        }
        catch (PlatformNotSupportedException e) when (profile == GraphicsProfile.Es30)
        {
            Console.WriteLine("  SKIP no OpenGL ES 3.0 context: " + e.Message);
            return;
        }

        var probe = new GlApi(window.GetProcAddress);
        if (probe.Profile != profile)
        {
            window.Dispose();
            Assert.True(profile == GraphicsProfile.Es30, "asked for desktop OpenGL and got ES");
            Console.WriteLine("  SKIP the window did not give an OpenGL ES context");
            return;
        }

        Console.WriteLine($"  {profile}: {probe.RendererName}, invalidate {probe.CanInvalidate}");
        using var s = new Scene(profile, window);
        (byte[] target, byte[] screen) = s.Picture();
        AssertDrawn(target);
        AssertDrawn(screen);
        int rasterized = s.Rasterized;
        Assert.Equal(0, s.Voxels.ResetCount);

        s.Recreate();
        Assert.Equal(1, s.Voxels.ResetCount);
        Assert.Equal(0, s.Voxels.SectionCount);
        Assert.Equal(1, s.Gl.ContextGeneration);
        Assert.True(s.Target.TextureHandle != 0 && s.Target.Width == Size && s.Smoothed.Width == Size);
        Assert.Equal(0u, s.Gl.GetError(), "restore");
        s.Upload();

        (byte[] targetAfter, byte[] screenAfter) = s.Picture();
        Assert.Equal(0, Differences(target, targetAfter), "render target pixels that differ");
        Assert.Equal(0, Differences(screen, screenAfter), "window pixels that differ");
        Assert.True(s.Rasterized > rasterized, "glyphs were not rasterised again");
    }

    /// <summary>The wall is white times the red checkerboard, the HUD square magenta and the sky blue.</summary>
    private static void AssertDrawn(byte[] pixels)
    {
        static (int R, int G, int B) At(byte[] p, int x, int y) => (p[(y * Size + x) * 4], p[(y * Size + x) * 4 + 1], p[(y * Size + x) * 4 + 2]);
        (int r, int g, int b) = At(pixels, 190, 60);
        Assert.True(r > 100 && g == 0 && b == 0, $"wall {r} {g} {b}");
        Assert.Equal((255, 0, 255), At(pixels, 5, Size - 6));
        Assert.InRange(At(pixels, 150, 198).B, 90, 99);
    }

    private static int Differences(byte[] a, byte[] b)
    {
        int count = 0;
        for (int i = 0; i < a.Length; i += 4)
        {
            count += a.AsSpan(i, 4).SequenceEqual(b.AsSpan(i, 4)) ? 0 : 1;
        }

        return count;
    }
}
