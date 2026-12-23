using System;
using RedStrata.World.Voxels;

namespace RedStrata.Meshing;

public sealed partial class SectionMesher
{
    // Corner offsets (0 = low, 1 = high) in tangent space, CCW when seen from the normal side.
    private static readonly int[] PosU = { 0, 1, 1, 0 };
    private static readonly int[] PosV = { 0, 0, 1, 1 };
    private static readonly int[] NegU = { 0, 0, 1, 1 };
    private static readonly int[] NegV = { 0, 1, 1, 0 };

    private void SliceFaces(int axis, int sign, int d, MeshBuffer output)
    {
        int t1 = (axis + 1) % 3;
        int t2 = (axis + 2) % 3;
        int step = sign * Stride[axis];
        Span<int> o = stackalloc int[3];
        Span<int> us = stackalloc int[4];
        Span<int> vs = stackalloc int[4];
        Span<int> ao = stackalloc int[4];
        Span<byte> light = stackalloc byte[4];
        (sign > 0 ? PosU : NegU).CopyTo(us);
        (sign > 0 ? PosV : NegV).CopyTo(vs);

        for (int v = 0; v < SectionSize; v++)
        {
            for (int u = 0; u < SectionSize; u++)
            {
                o[axis] = d;
                o[t1] = u;
                o[t2] = v;
                int ci = CacheIndex(o[0], o[1], o[2]);
                int n = ci + step;
                VoxelAppearance app = _cache[ci];
                int m = u + v * SectionSize;
                _maskSet[m] = false;
                if ((_opaque[n] && (_smooth is null || axis == 1 || !SectionInput.MayBeLower(_smooth, SectionInput.ToSmooth(n)))) || !IsFaceVisible(app, _cache[n]))
                {
                    continue;
                }

                for (int k = 0; k < 4; k++)
                {
                    ao[k] = app.Emissive ? 3 : CornerAo(n, t1, t2, us[k], vs[k]);
                    light[k] = CornerLight(n, t1, t2, us[k], vs[k]);
                }

                bool uniform = true;
                for (int k = 1; k < 4; k++)
                {
                    uniform &= ao[k] == ao[0] && light[k] == light[0];
                }

                if (uniform)
                {
                    _maskSet[m] = true;
                    _maskApp[m] = app;
                    _maskAo[m] = (byte)ao[0];
                    _maskLight[m] = light[0];
                }
                else
                {
                    EmitQuad(output, axis, sign, o, 1, 1, app, ao, light);
                }
            }
        }

        for (int v = 0; v < SectionSize; v++)
        {
            for (int u = 0; u < SectionSize; u++)
            {
                int m = u + v * SectionSize;
                if (!_maskSet[m])
                {
                    continue;
                }

                VoxelAppearance key = _maskApp[m];
                byte keyAo = _maskAo[m];
                byte keyLight = _maskLight[m];
                int w = 1;
                while (u + w < SectionSize && MaskMatch(m + w, key, keyAo, keyLight))
                {
                    w++;
                }

                int h = 1;
                while (v + h < SectionSize && RowMatches(v + h, u, w, key, keyAo, keyLight))
                {
                    h++;
                }

                o[axis] = d;
                o[t1] = u;
                o[t2] = v;
                for (int k = 0; k < 4; k++)
                {
                    ao[k] = keyAo;
                    light[k] = keyLight;
                }

                EmitQuad(output, axis, sign, o, w, h, key, ao, light);
                ClearMask(u, v, w, h);
            }
        }
    }

    /// <summary>True if the cube mesher draws the face of a cell towards a neighbour that is not full.</summary>
    internal static bool IsFaceVisible(VoxelAppearance face, VoxelAppearance neighbor)
    {
        if (face.Mode is VoxelRenderMode.Invisible or VoxelRenderMode.Cross or VoxelRenderMode.Surface)
        {
            return false;
        }

        // Translucent faces are hidden only by an identical translucent neighbour.
        return !(face.Mode == VoxelRenderMode.Translucent && neighbor == face);
    }

    private bool MaskMatch(int index, VoxelAppearance key, byte ao, byte light)
    {
        return _maskSet[index] && _maskAo[index] == ao && _maskLight[index] == light && _maskApp[index] == key;
    }

    private bool RowMatches(int row, int u0, int w, VoxelAppearance key, byte ao, byte light)
    {
        for (int du = 0; du < w; du++)
        {
            if (!MaskMatch(u0 + du + row * SectionSize, key, ao, light))
            {
                return false;
            }
        }

        return true;
    }

    private void ClearMask(int u0, int v0, int w, int h)
    {
        for (int dv = 0; dv < h; dv++)
        {
            for (int du = 0; du < w; du++)
            {
                _maskSet[u0 + du + (v0 + dv) * SectionSize] = false;
            }
        }
    }

    /// <summary>Ambient occlusion level (0 darkest, 3 open) for a face corner, from opaque cells around cache index <paramref name="n"/>.</summary>
    private int CornerAo(int n, int t1, int t2, int cu, int cv)
    {
        int su = cu == 0 ? -1 : 1;
        int sv = cv == 0 ? -1 : 1;
        int side1 = n + su * Stride[t1];
        int side2 = n + sv * Stride[t2];
        int corner = side1 + sv * Stride[t2];
        bool s1 = _opaque[side1];
        bool s2 = _opaque[side2];
        if (s1 && s2)
        {
            return 0;
        }

        return 3 - ((s1 ? 1 : 0) + (s2 ? 1 : 0) + (_opaque[corner] ? 1 : 0));
    }

    /// <summary>Corner light: sky and block averaged separately over the non-opaque cells of the 2x2 block in front of the face.</summary>
    private byte CornerLight(int n, int t1, int t2, int cu, int cv)
    {
        int su = cu == 0 ? -1 : 1;
        int sv = cv == 0 ? -1 : 1;
        int a = n + su * Stride[t1];
        int b = n + sv * Stride[t2];
        int c = a + sv * Stride[t2];
        int sky = 0;
        int block = 0;
        int count = 0;
        AddLight(n, ref sky, ref block, ref count);
        AddLight(a, ref sky, ref block, ref count);
        AddLight(b, ref sky, ref block, ref count);
        AddLight(c, ref sky, ref block, ref count);
        if (count == 0)
        {
            return _light[n];
        }

        int half = count / 2;
        return (byte)(((sky + half) / count) | (((block + half) / count) << 4));
    }

    private void AddLight(int index, ref int sky, ref int block, ref int count)
    {
        if (_opaque[index])
        {
            return;
        }

        byte l = _light[index];
        sky += l & 15;
        block += l >> 4;
        count++;
    }

    private static byte Flags(int normal, int ao, VoxelAppearance app)
    {
        int f = normal | (ao << 3);
        if (app.Mode == VoxelRenderMode.Cutout || app.Mode == VoxelRenderMode.Cross)
        {
            f |= 0x20;
        }

        if (app.Emissive)
        {
            f |= 0x80;
        }

        return (byte)f;
    }

    private void EmitQuad(MeshBuffer output, int axis, int sign, Span<int> origin, int w, int h, VoxelAppearance app, Span<int> ao, Span<byte> light)
    {
        int t1 = (axis + 1) % 3;
        int t2 = (axis + 2) % 3;
        bool translucent = app.Mode == VoxelRenderMode.Translucent;
        int normal = axis * 2 + (sign < 0 ? 1 : 0);
        ushort layer = axis == 1 ? (sign > 0 ? app.TopLayer : app.BottomLayer) : app.SideLayer;
        int[] us = sign > 0 ? PosU : NegU;
        int[] vs = sign > 0 ? PosV : NegV;
        Span<int> p = stackalloc int[3];

        // Renderers split quads along the 0-2 diagonal; start at corner 1 when that diagonal would cut across
        // the darker pair, so occlusion interpolates evenly (winding is unchanged by the rotation).
        int start = ao[0] + ao[2] < ao[1] + ao[3] ? 1 : 0;
        for (int i = 0; i < 4; i++)
        {
            int k = (i + start) & 3;
            p[axis] = origin[axis] + (sign > 0 ? 1 : 0);
            p[t1] = origin[t1] + us[k] * w;
            p[t2] = origin[t2] + vs[k] * h;
            byte flags = (byte)(Flags(normal, ao[k], app) | (start << 6));
            output.Add(translucent, (byte)p[0], (byte)p[1], (byte)p[2], flags, layer, light[k], app.Tint);
        }
    }
}
