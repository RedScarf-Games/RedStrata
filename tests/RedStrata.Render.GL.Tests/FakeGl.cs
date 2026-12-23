using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace RedStrata.Render.GL.Tests;

/// <summary>
/// An OpenGL that draws nothing and remembers what the HUD sends. Shared with the UI tests. Callbacks from function pointers need static state,
/// so only one at a time.
/// </summary>
internal static unsafe class FakeGl
{
    private static readonly List<float> Pending = new();
    private static uint s_nextTexture;

    /// <summary>One quad of the HUD. Glyphs of the 8x8 font have layer -1, smooth ones -2.</summary>
    public readonly record struct Quad(float X, float Y, float W, float H, float U0, float V0, float U1, float V1, uint Argb, float Layer)
    {
        public bool IsFlat => U0 < 0;
    }

    public readonly record struct Upload(int X, int Y, int W, int H, byte[] Pixels);

    /// <summary>Off while allocations are counted.</summary>
    public static bool Recording { get; set; } = true;

    /// <summary>Quads of every draw call.</summary>
    public static List<Quad[]> Draws { get; } = new();

    /// <summary>Bitmaps written into textures, with the number of draw calls before each.</summary>
    public static List<(int DrawsBefore, Upload Bitmap)> Uploads { get; } = new();

    public static GlApi Create()
    {
        Recording = true;
        Draws.Clear();
        Uploads.Clear();
        s_nextTexture = 0;
        return new GlApi(static name => name switch
        {
            "glGetShaderiv" or "glGetProgramiv" => (nint)(delegate* unmanaged<uint, uint, int*, void>)&Succeed,
            "glGenTextures" => (nint)(delegate* unmanaged<int, uint*, void>)&GenTexture,
            "glBufferData" => (nint)(delegate* unmanaged<uint, nint, void*, uint, void>)&BufferData,
            "glDrawArrays" => (nint)(delegate* unmanaged<uint, int, int, void>)&DrawArrays,
            "glTexSubImage2D" => (nint)(delegate* unmanaged<uint, int, int, int, int, int, uint, uint, void*, void>)&TexSubImage2D,

            // The caller cleans up the arguments on every 64-bit platform, so one function can stand for all others.
            _ => (nint)(delegate* unmanaged<nint>)&Nothing,
        });
    }

    /// <summary>Draws one frame and returns its quads.</summary>
    public static List<Quad> Frame(HudRenderer hud, int width, int height, Action draw)
    {
        Draws.Clear();
        hud.Begin(width, height);
        draw();
        hud.End();
        var all = new List<Quad>();
        foreach (Quad[] quads in Draws)
        {
            all.AddRange(quads);
        }

        return all;
    }

    [UnmanagedCallersOnly]
    private static nint Nothing() => 0;

    [UnmanagedCallersOnly]
    private static void Succeed(uint id, uint name, int* value) => *value = 1;

    [UnmanagedCallersOnly]
    private static void GenTexture(int count, uint* textures) => *textures = ++s_nextTexture;

    [UnmanagedCallersOnly]
    private static void BufferData(uint target, nint size, void* data, uint usage)
    {
        if (Recording && data != null)
        {
            Pending.Clear();
            Pending.AddRange(new ReadOnlySpan<float>(data, (int)(size / sizeof(float))));
        }
    }

    [UnmanagedCallersOnly]
    private static void DrawArrays(uint mode, int first, int count)
    {
        if (!Recording)
        {
            return;
        }

        var quads = new Quad[count / 6];
        for (int i = 0; i < quads.Length; i++)
        {
            int a = i * HudVertices.FloatsPerQuad, b = a + (2 * HudVertices.FloatsPerVertex);
            uint argb = (Channel(a + 7) << 24) | (Channel(a + 4) << 16) | (Channel(a + 5) << 8) | Channel(a + 6);
            quads[i] = new Quad(Pending[a], Pending[a + 1], Pending[b] - Pending[a], Pending[b + 1] - Pending[a + 1],
                Pending[a + 2], Pending[a + 3], Pending[b + 2], Pending[b + 3], argb, Pending[a + 8]);
        }

        Draws.Add(quads);
    }

    [UnmanagedCallersOnly]
    private static void TexSubImage2D(uint target, int level, int x, int y, int w, int h, uint format, uint type, void* pixels)
    {
        if (Recording)
        {
            Uploads.Add((Draws.Count, new Upload(x, y, w, h, new ReadOnlySpan<byte>(pixels, w * h).ToArray())));
        }
    }

    private static uint Channel(int index) => (uint)MathF.Round(Pending[index] * 255);
}
