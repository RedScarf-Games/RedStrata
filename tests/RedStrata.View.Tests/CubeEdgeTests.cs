using System;
using System.Collections.Generic;
using System.Linq;
using RedStrata.Core.Mathematics;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Render.GL;
using RedStrata.Testing;

namespace RedStrata.View.Tests;

/// <summary>
/// What the overlap of cube faces does at their edges, with single quads in front of a sky of one colour. Needs Windows and a graphics driver.
/// </summary>
public sealed unsafe class CubeEdgeTests
{
    private const int Size = 600;
    private const int Cutout = 32, Emissive = 128;

    [Test(Category = "gl")]
    public void FacesOfAllDirectionsClose()
    {
        using var s = new Stage(GraphicsProfile.Desktop33);
        FacesClose(s);
    }

    [Test(Category = "gl")]
    public void FacesOfAllDirectionsCloseOnEs()
    {
        using var s = new Stage(GraphicsProfile.Es30);
        FacesClose(s);
    }

    private static void FacesClose(Stage s)
    {
        for (int normal = 0; normal < 6; normal++)
        {
            foreach (int turn in new[] { 0, 1 })
            {
                // One face of 16 x 8 m beside eight of 2 x 8 m, so that corners lie on an edge.
                var quads = new List<byte>();
                Quad(quads, normal, turn, 0, 0, 16, 8, 0, Emissive);
                for (int i = 0; i < 8; i++)
                {
                    Quad(quads, normal, turn, i * 2, 8, 2, 8, 0, Emissive);
                }

                s.Set(quads, []);
                int holes = 0;
                for (int n = 0; n < 40; n++)
                {
                    // Close enough that the faces fill the picture.
                    holes += s.Count(s.InFrontOf(normal, 5), static (r, g, b) => r > 250 && g < 5 && b > 250);
                }

                Assert.Equal(0, holes, $"normal {normal}, turned {turn}");
            }
        }
    }

    [Test(Category = "gl")]
    public void TexturesDoNotStartAgainInTheOverlap()
    {
        // The rows of the picture at two opposite edges have colours that must not be seen at the other edge.
        using var s = new Stage(GraphicsProfile.Desktop33);
        foreach (int flags in new[] { Emissive, Emissive | Cutout })
        {
            for (int normal = 0; normal < 6; normal++)
            {
                var quads = new List<byte>();
                Quad(quads, normal, normal & 1, 6, 6, 4, 4, 1, flags);
                s.Set(quads, []);
                int wrong = 0, seen = 0;
                for (int n = 0; n < 60; n++)
                {
                    byte[] p = s.Draw(s.InFrontOf(normal, 14));
                    for (int y = 1; y < Size - 1; y++)
                    {
                        for (int x = 1; x < Size - 1; x++)
                        {
                            // Red is the first column, green the last one: in a wide face they only touch each other.
                            int i = ((y * Size) + x) * 4;
                            bool red = Is(p, i, 255, 0, 0), green = Is(p, i, 0, 255, 0);
                            seen += red || green ? 1 : 0;
                            if (red || green)
                            {
                                bool sky = false, blue = false;
                                for (int k = 0; k < 9; k++)
                                {
                                    int j = i + ((((k % 3) - 1) + (((k / 3) - 1) * Size)) * 4);
                                    sky |= Is(p, j, 255, 0, 255);
                                    blue |= Is(p, j, 0, 0, 255) || (red ? Is(p, j, 255, 0, 0) && j != i : Is(p, j, 0, 255, 0) && j != i);
                                }

                                wrong += sky && !blue ? 1 : 0;
                            }
                        }
                    }
                }

                Assert.True(seen > 1000 && wrong == 0, $"normal {normal}, flags {flags}: {wrong} of {seen}");
            }
        }
    }

    [Test(Category = "gl")]
    public void TranslucentFacesAreNotBlendedTwice()
    {
        using var s = new Stage(GraphicsProfile.Desktop33);
        var quads = new List<byte>();
        for (int i = 0; i < 64; i++)
        {
            Quad(quads, 2, i & 1, i % 8 * 2, i / 8 * 2, 2, 2, 2, Emissive);
        }

        s.Set([], quads);
        for (int n = 0; n < 40; n++)
        {
            int twice = s.Count(s.InFrontOf(2, 5), static (r, g, b) => !(r > 250 && b > 250) && g is < 120 or > 136);
            Assert.Equal(0, twice);
        }
    }

    private static bool Is(byte[] p, int i, int r, int g, int b) => Math.Abs(p[i] - r) < 3 && Math.Abs(p[i + 1] - g) < 3 && Math.Abs(p[i + 2] - b) < 3;

    /// <summary>A quad in the middle of the section, in the order of the mesher.</summary>
    private static void Quad(List<byte> to, int normal, int turn, int u, int v, int w, int h, int layer, int flags)
    {
        int axis = normal / 2;
        for (int i = 0; i < 4; i++)
        {
            int k = (i + turn) & 3;
            (int a, int b) = (((k + 1) & 2) >> 1, (k & 2) >> 1);
            (a, b) = (normal & 1) == 0 ? (a, b) : (b, a);
            byte[] at = new byte[3];
            at[axis] = 8;
            at[(axis + 1) % 3] = (byte)(u + (a * w));
            at[(axis + 2) % 3] = (byte)(v + (b * h));
            to.AddRange([at[0], at[1], at[2], (byte)(normal | 24 | (turn << 6) | flags), (byte)layer, 0, 15, 0]);
        }
    }

    private sealed class Stage : IDisposable
    {
        private readonly IDesktopWindow _window;
        private readonly VoxelRenderer _renderer;
        private readonly RenderTarget _target;
        private readonly GlTextureArray _textures;
        private readonly Random _random = new(3);
        private readonly byte[] _pixels = new byte[Size * Size * 4];

        public Stage(GraphicsProfile profile)
        {
            _window = Win32GameWindow.Create(new GameWindowOptions { Title = "RedStrata edges", Width = 320, Height = 320, Hidden = true, Profile = profile });
            var gl = new GlApi(_window.GetProcAddress);
            _renderer = new VoxelRenderer(gl);
            _target = new RenderTarget(gl);
            Assert.True(_target.Resize(Size, Size));

            // White; blue with a red column at the left and top and a green one at the right and bottom; half transparent grey.
            byte[] layers = new byte[3 * 16 * 16 * 4];
            for (int i = 0; i < 3 * 256; i++)
            {
                int x = i % 16, y = i / 16 % 16;
                byte[] color = (i / 256) switch
                {
                    0 => [255, 255, 255, 255],
                    1 => x == 0 || y == 0 ? [255, 0, 0, 255] : x == 15 || y == 15 ? [0, 255, 0, 255] : [0, 0, 255, 255],
                    _ => [255, 255, 255, 128],
                };
                color.CopyTo(layers, i * 4);
            }

            _textures = GlTextureArray.Create(gl, 16, 16, 3, 1, layers);
            _renderer.SetTextures(_textures);
        }

        public void Set(List<byte> opaque, List<byte> translucent) =>
            _renderer.SetSection(0, 0, 0, opaque.ToArray(), opaque.Count / 8, translucent.ToArray(), translucent.Count / 8);

        /// <summary>Some metres away from the middle of the face, which is at 8, 8, 8, and turned a little.</summary>
        public Camera InFrontOf(int normal, double metres)
        {
            double side = (normal & 1) == 0 ? 1 : -1, a = (_random.NextDouble() - 0.5) * 1.5, b = (_random.NextDouble() - 0.5) * 1.5;
            double tilt = (_random.NextDouble() - 0.5) * 0.3, yaw = (_random.NextDouble() - 0.5) * 0.3;
            (Double3 at, double y, double p) = (normal / 2) switch
            {
                0 => (new Double3(side * metres, a, b), side > 0 ? -Math.PI / 2 : Math.PI / 2, 0.0),
                1 => (new Double3(a, side * metres, b), yaw * 20, side > 0 ? -1.5 : 1.5),
                _ => (new Double3(a, b, side * metres), side > 0 ? Math.PI : 0, 0.0),
            };
            return new Camera(new Double3(8, 8, 8) + at, y + yaw, p + (normal / 2 == 1 ? 0 : tilt), 0.8, Size, Size);
        }

        public byte[] Draw(Camera camera)
        {
            _target.Begin();
            _renderer.Render(camera, new RenderEnvironment(1, 0, 1, 100_000, 200_000, 1));
            _target.End();
            uint buffer = 0;
            ((delegate* unmanaged<int, uint*, void>)_window.GetProcAddress("glGenFramebuffers"))(1, &buffer);
            var bind = (delegate* unmanaged<uint, uint, void>)_window.GetProcAddress("glBindFramebuffer");
            bind(0x8D40, buffer);
            ((delegate* unmanaged<uint, uint, uint, uint, int, void>)_window.GetProcAddress("glFramebufferTexture2D"))(0x8D40, 0x8CE0, 0x0DE1, _target.TextureHandle, 0);
            fixed (byte* p = _pixels)
            {
                ((delegate* unmanaged<int, int, int, int, uint, uint, void*, void>)_window.GetProcAddress("glReadPixels"))(0, 0, Size, Size, 0x1908, 0x1401, p);
            }

            bind(0x8D40, 0);
            ((delegate* unmanaged<int, uint*, void>)_window.GetProcAddress("glDeleteFramebuffers"))(1, &buffer);
            return _pixels;
        }

        public int Count(Camera camera, Func<int, int, int, bool> which)
        {
            byte[] p = Draw(camera);
            int count = 0;
            for (int i = 0; i < p.Length; i += 4)
            {
                count += which(p[i], p[i + 1], p[i + 2]) ? 1 : 0;
            }

            return count;
        }

        public void Dispose()
        {
            _textures.Dispose();
            _target.Dispose();
            _renderer.Dispose();
            _window.Dispose();
        }
    }
}
