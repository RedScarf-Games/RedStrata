using System;

namespace RedStrata.Render.GL;

/// <summary>Pure vertex math for the HUD: no GL calls, fully testable.</summary>
/// <remarks>Vertex layout: pos float2, uv float2, colour float4, layer float (9 floats). A uv of (-1,-1) means solid colour; layer -1 samples the 8x8 font atlas, layer -2 the smooth font atlas, layer >= 0 the sprite array.</remarks>
public static class HudVertices
{
    /// <summary>Floats per vertex.</summary>
    public const int FloatsPerVertex = 9;

    /// <summary>Floats per quad (two triangles, six vertices).</summary>
    public const int FloatsPerQuad = 6 * FloatsPerVertex;

    /// <summary>Atlas width in pixels.</summary>
    public const int AtlasWidth = 128;

    /// <summary>Atlas height in pixels.</summary>
    public const int AtlasHeight = (Font8x8.GlyphCount + CellsPerRow - 1) / CellsPerRow * 8;

    /// <summary>Glyph cells per atlas row.</summary>
    public const int CellsPerRow = 16;

    /// <summary>Writes a textured or solid quad as two triangles. Returns the number of floats written (54).</summary>
    public static int AppendQuad(Span<float> dst, float x, float y, float w, float h,
        float u0, float v0, float u1, float v1, float r, float g, float b, float a, float layer = -1f)
    {
        if (dst.Length < FloatsPerQuad)
        {
            throw new ArgumentException("Destination too small for a quad.", nameof(dst));
        }

        float right = x + w;
        float bottom = y + h;
        int o = 0;
        Vertex(dst, ref o, x, y, u0, v0, r, g, b, a, layer);          // top-left
        Vertex(dst, ref o, right, y, u1, v0, r, g, b, a, layer);      // top-right
        Vertex(dst, ref o, right, bottom, u1, v1, r, g, b, a, layer); // bottom-right
        Vertex(dst, ref o, x, y, u0, v0, r, g, b, a, layer);          // top-left
        Vertex(dst, ref o, right, bottom, u1, v1, r, g, b, a, layer); // bottom-right
        Vertex(dst, ref o, x, bottom, u0, v1, r, g, b, a, layer);     // bottom-left
        return o;
    }

    /// <summary>Floats written by <see cref="AppendNineSlice"/> (nine quads).</summary>
    public const int FloatsPerNineSlice = 9 * FloatsPerQuad;

    /// <summary>
    /// Writes a nine-slice sprite as nine quads. Corners are <paramref name="border"/> screen pixels; the source border
    /// is fixed at 4/16 of the texture. Returns the floats written.
    /// </summary>
    public static int AppendNineSlice(Span<float> dst, int layer, float x, float y, float w, float h, float border,
        float r, float g, float b, float a)
    {
        if (dst.Length < FloatsPerNineSlice)
        {
            throw new ArgumentException("Destination too small for a nine-slice.", nameof(dst));
        }

        // Never let the borders overlap on small rectangles.
        float bx = Math.Min(border, w * 0.5f);
        float by = Math.Min(border, h * 0.5f);
        float s = 4f / 16f, right = 1f; // Not constants: a debug build allocates for constant data.
        Span<float> xs = stackalloc float[4] { x, x + bx, x + w - bx, x + w };
        Span<float> ys = stackalloc float[4] { y, y + by, y + h - by, y + h };
        Span<float> us = stackalloc float[4] { 0f, s, 1f - s, right };
        int written = 0;
        for (int row = 0; row < 3; row++)
        {
            for (int col = 0; col < 3; col++)
            {
                written += AppendQuad(dst.Slice(written), xs[col], ys[row], xs[col + 1] - xs[col], ys[row + 1] - ys[row],
                    us[col], us[row], us[col + 1], us[row + 1], r, g, b, a, layer);
            }
        }

        return written;
    }

    /// <summary>Atlas UV rectangle for a character (uses '?' for unknown characters).</summary>
    public static void GlyphUv(char c, out float u0, out float v0, out float u1, out float v1)
    {
        int index = Font8x8.Index(c);
        int col = index % CellsPerRow;
        int row = index / CellsPerRow;
        u0 = col * 8f / AtlasWidth;
        v0 = row * 8f / AtlasHeight;
        u1 = (col + 1) * 8f / AtlasWidth;
        v1 = (row + 1) * 8f / AtlasHeight;
    }

    /// <summary>Builds the R8 atlas pixels of the 8x8 font (255 = lit, 0 = dark), row-major.</summary>
    public static byte[] BuildAtlasPixels()
    {
        byte[] pixels = new byte[AtlasWidth * AtlasHeight];
        for (int index = 0; index < Font8x8.GlyphCount; index++)
        {
            int ox = (index % CellsPerRow) * 8;
            int oy = (index / CellsPerRow) * 8;
            ReadOnlySpan<byte> glyph = Font8x8.Data.Slice(index * Font8x8.GlyphBytes, Font8x8.GlyphBytes);
            for (int y = 0; y < 8; y++)
            {
                for (int x = 0; x < 8; x++)
                {
                    if ((glyph[y] & (0x80 >> x)) != 0)
                    {
                        pixels[(oy + y) * AtlasWidth + ox + x] = 255;
                    }
                }
            }
        }

        return pixels;
    }

    /// <summary>
    /// Cuts quads to a rectangle, texture coordinates included, and closes the gaps. Quads outside it are removed. Returns the floats kept.
    /// </summary>
    internal static int ClipQuads(Span<float> quads, float left, float top, float right, float bottom)
    {
        const int opposite = 2 * FloatsPerVertex; // The bottom-right corner; the top-left one is first.
        int kept = 0;
        for (int at = 0; at + FloatsPerQuad <= quads.Length; at += FloatsPerQuad)
        {
            Span<float> q = quads.Slice(at, FloatsPerQuad);
            float x0 = q[0], y0 = q[1], x1 = q[opposite], y1 = q[opposite + 1];
            float cx0 = Math.Max(x0, left), cy0 = Math.Max(y0, top), cx1 = Math.Min(x1, right), cy1 = Math.Min(y1, bottom);
            if (!(cx1 > cx0 && cy1 > cy0))
            {
                continue;
            }

            float u0 = q[2], v0 = q[3];
            float du = (q[opposite + 2] - u0) / (x1 - x0), dv = (q[opposite + 3] - v0) / (y1 - y0);
            kept += AppendQuad(quads[kept..], cx0, cy0, cx1 - cx0, cy1 - cy0,
                u0 + ((cx0 - x0) * du), v0 + ((cy0 - y0) * dv), u0 + ((cx1 - x0) * du), v0 + ((cy1 - y0) * dv),
                q[4], q[5], q[6], q[7], q[8]);
        }

        return kept;
    }

    private static void Vertex(Span<float> dst, ref int o, float x, float y, float u, float v,
        float r, float g, float b, float a, float layer)
    {
        dst[o + 8] = layer;
        dst[o] = x;
        dst[o + 1] = y;
        dst[o + 2] = u;
        dst[o + 3] = v;
        dst[o + 4] = r;
        dst[o + 5] = g;
        dst[o + 6] = b;
        dst[o + 7] = a;
        o += FloatsPerVertex;
    }
}
