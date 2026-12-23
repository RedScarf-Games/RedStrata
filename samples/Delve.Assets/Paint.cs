using System;
using RedStrata.Core.Determinism;

namespace Delve.Assets;

/// <summary>A 16x16 RGBA8 pixel canvas with deterministic per-pixel noise and small drawing helpers.</summary>
internal sealed class Canvas
{
    public const int N = 16;

    public readonly byte[] Data = new byte[N * N * 4];
    public readonly ulong Seed;

    public Canvas(string name)
    {
        ulong s = 0xDE17E5EEDUL;
        foreach (char ch in name)
        {
            s = Hash64.Mix(s, ch);
        }
        Seed = s;
    }

    /// <summary>Packs an opaque colour as 0xRRGGBB.</summary>
    public static uint C(int r, int g, int b) => (uint)((r << 16) | (g << 8) | b);

    /// <summary>Adds <paramref name="d"/> to every channel, clamped.</summary>
    public static uint Shade(uint c, int d)
    {
        int r = Math.Clamp((int)((c >> 16) & 0xFF) + d, 0, 255);
        int g = Math.Clamp((int)((c >> 8) & 0xFF) + d, 0, 255);
        int b = Math.Clamp((int)(c & 0xFF) + d, 0, 255);
        return C(r, g, b);
    }

    /// <summary>Deterministic value 0..255 for a pixel.</summary>
    public int Rand(int x, int y, int salt = 0) => (int)(Hash64.Mix2(Seed + (ulong)salt, x, y) & 0xFF);

    public static uint Pick(ReadOnlySpan<uint> palette, int r) => palette[(r * palette.Length) >> 8];

    public void Set(int x, int y, uint rgb, int a = 255)
    {
        if ((uint)x >= N || (uint)y >= N)
        {
            return;
        }
        int i = (y * N + x) * 4;
        Data[i] = (byte)(rgb >> 16);
        Data[i + 1] = (byte)(rgb >> 8);
        Data[i + 2] = (byte)rgb;
        Data[i + 3] = (byte)a;
    }

    public int Alpha(int x, int y) => (uint)x >= N || (uint)y >= N ? 0 : Data[(y * N + x) * 4 + 3];

    public uint Rgb(int x, int y)
    {
        int i = (y * N + x) * 4;
        return C(Data[i], Data[i + 1], Data[i + 2]);
    }

    public void Fill(uint rgb, int a = 255)
    {
        for (int y = 0; y < N; y++)
        {
            for (int x = 0; x < N; x++)
            {
                Set(x, y, rgb, a);
            }
        }
    }

    /// <summary>Fills with noisy palette picks; <paramref name="cell"/> makes blocky blobs.</summary>
    public void FillNoise(ReadOnlySpan<uint> palette, int salt = 0, int cell = 1, int a = 255)
    {
        for (int y = 0; y < N; y++)
        {
            for (int x = 0; x < N; x++)
            {
                Set(x, y, Pick(palette, Rand(x / cell, y / cell, salt)), a);
            }
        }
    }

    public void Rect(int x0, int y0, int x1, int y1, uint rgb, int a = 255)
    {
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                Set(x, y, rgb, a);
            }
        }
    }

    /// <summary>Horizontal run of pixels on row <paramref name="y"/>.</summary>
    public void Row(int y, int x0, int x1, uint rgb) => Rect(x0, y, x1, y, rgb);

    public void Line(int x0, int y0, int x1, int y1, uint rgb, int a = 255)
    {
        int dx = Math.Abs(x1 - x0), dy = -Math.Abs(y1 - y0);
        int sx = x0 < x1 ? 1 : -1, sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        while (true)
        {
            Set(x0, y0, rgb, a);
            if (x0 == x1 && y0 == y1)
            {
                break;
            }
            int e2 = 2 * err;
            if (e2 >= dy)
            {
                err += dy;
                x0 += sx;
            }
            if (e2 <= dx)
            {
                err += dx;
                y0 += sy;
            }
        }
    }

    /// <summary>Filled disc; centre and radius in pixel units (centre may be fractional).</summary>
    public void Disc(double cx, double cy, double r, uint rgb, int a = 255)
    {
        for (int y = 0; y < N; y++)
        {
            for (int x = 0; x < N; x++)
            {
                double dx = x + 0.5 - cx, dy = y + 0.5 - cy;
                if (dx * dx + dy * dy <= r * r)
                {
                    Set(x, y, rgb, a);
                }
            }
        }
    }

    /// <summary>Draws a 1-px outline colour on transparent pixels that touch an opaque pixel.</summary>
    public void Outline(uint rgb)
    {
        bool[] mark = new bool[N * N];
        for (int y = 0; y < N; y++)
        {
            for (int x = 0; x < N; x++)
            {
                if (Alpha(x, y) == 0 && (Alpha(x - 1, y) > 0 || Alpha(x + 1, y) > 0 || Alpha(x, y - 1) > 0 || Alpha(x, y + 1) > 0))
                {
                    mark[y * N + x] = true;
                }
            }
        }
        for (int i = 0; i < mark.Length; i++)
        {
            if (mark[i])
            {
                Set(i % N, i / N, rgb);
            }
        }
    }

    /// <summary>Bevelled frame: light top/left, dark bottom/right, <paramref name="width"/> px thick.</summary>
    public void Bevel(uint light, uint dark, int width)
    {
        for (int k = 0; k < width; k++)
        {
            for (int i = k; i < N - k; i++)
            {
                Set(i, k, light);
                Set(k, i, light);
            }
            for (int i = k; i < N - k; i++)
            {
                Set(i, N - 1 - k, dark);
                Set(N - 1 - k, i, dark);
            }
        }
    }
}
