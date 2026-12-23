using System;

namespace RedStrata.Meshing;

/// <summary>
/// Draws surface cells as steps: a flat top at the height of the land and upright sides down to the land next to it. Equal faces
/// next to each other become one quad. Land of a <see cref="World.MaterialFlags.Smooth"/> material gets slopes, in the shape that
/// <see cref="World.Voxels.SmoothLand"/> gives it. The default of the view.
/// </summary>
/// <remarks>
/// Full cells give the faces, the light and the occlusion that <see cref="SectionMesher"/> gives opaque cubes. A low step takes
/// away as much light as it is high. Each quad is 1/256 m larger on all sides than what it covers. Otherwise single pixels between two
/// quads would stay free where the corner of one lies on the edge of the other, and at the border of a section.
/// </remarks>
public sealed partial class SteppedMesher : ISurfaceMesher
{
    private const int Size = SectionMesher.SectionSize;
    private const int Unit = SurfaceVertex.UnitsPerMetre;

    private const int StepX = 1;
    private const int StepY = SectionInput.Dim;
    private const int StepZ = SectionInput.Dim * SectionInput.Dim;

    private readonly Face[] _faces = new Face[Size * Size]; // of one slice: u + 16 v
    private SectionInput _cells = null!;
    private SurfaceMesh _output = null!;
    private bool _slopes; // some cells are drawn by Slopes

    /// <summary>One step of the vertices, 4 mm. In the picture it is at most a pixel at a few metres. Tests take it away.</summary>
    internal int Overlap { get; init; } = 1;

    /// <inheritdoc />
    public void Build(in SurfaceInput input, SurfaceMesh output)
    {
        ArgumentNullException.ThrowIfNull(output);
        (_cells, _output) = (input.Cells, output);
        _slopes = _cells.HasSmooth && Slopes();
        for (int slice = 0; slice < Size; slice++)
        {
            Tops(slice);
            Bottoms(slice);
            Sides(slice, alongX: true, 1);
            Sides(slice, alongX: true, -1);
            Sides(slice, alongX: false, 1);
            Sides(slice, alongX: false, -1);
        }

        (_cells, _output) = (null!, null!);
    }

    private static int Index(int x, int y, int z) => x + 1 + ((y + 1) * StepY) + ((z + 1) * StepZ);

    /// <summary>Solid part of a cell from below, 0 to 256.</summary>
    private int Height(int at) => _cells.Opaque[at] ? Unit : _cells.Fill[at];

    private bool IsSurface(int at) => _cells.Appearance[at].Mode == VoxelRenderMode.Surface;

    private bool IsMine(int at) => IsSurface(at) && !(_slopes && _isSlope[at]);

    private void Tops(int y)
    {
        bool any = false;
        Span<int> occlusion = stackalloc int[4];
        Span<byte> light = stackalloc byte[4];
        for (int x = 0; x < Size; x++)
        {
            for (int z = 0; z < Size; z++)
            {
                int at = Index(x, y, z);
                _faces[z + (x * Size)].Set = false;
                if (!IsMine(at))
                {
                    continue;
                }

                // Land in the cell above lies on a full one, however low it is.
                int height = Height(at);
                bool full = height == Unit;
                if (full && Height(at + StepY) > 0)
                {
                    continue;
                }

                VoxelAppearance look = _cells.Appearance[at];
                int front = full ? at + StepY : at;
                int rest = full ? 0 : height;
                for (int k = 0; k < 4; k++)
                {
                    int a = front + (Side(k & 1) * StepZ), b = front + (Side(k >> 1) * StepX);
                    int corner = a + b - front;
                    occlusion[k] = look.Emissive ? SurfaceVertex.Open : Occlusion(Rise(a, rest), Rise(b, rest), Rise(corner, rest));
                    light[k] = Light(front, a, b, corner);
                }

                int top = (y * Unit) + height;
                if (!Keep(z + (x * Size), look, top, top, occlusion, light, ref any))
                {
                    Emit(1, 1, top, z * Unit, (z + 1) * Unit, x * Unit, (x + 1) * Unit, look, occlusion, light);
                }
            }
        }

        if (any)
        {
            MergeFlat(1);
        }
    }

    private void Bottoms(int y)
    {
        bool any = false;
        Span<int> occlusion = stackalloc int[4];
        Span<byte> light = stackalloc byte[4];
        for (int x = 0; x < Size; x++)
        {
            for (int z = 0; z < Size; z++)
            {
                int at = Index(x, y, z);
                _faces[z + (x * Size)].Set = false;
                int front = at - StepY;
                if (!IsSurface(at) || _cells.Opaque[front])
                {
                    continue;
                }

                VoxelAppearance look = _cells.Appearance[at];
                for (int k = 0; k < 4; k++)
                {
                    int a = front + (Side(k & 1) * StepZ), b = front + (Side(k >> 1) * StepX);
                    int corner = a + b - front;
                    occlusion[k] = look.Emissive ? SurfaceVertex.Open : Occlusion(Full(a), Full(b), Full(corner));
                    light[k] = Light(front, a, b, corner);
                }

                if (!Keep(z + (x * Size), look, y * Unit, y * Unit, occlusion, light, ref any))
                {
                    Emit(1, -1, y * Unit, z * Unit, (z + 1) * Unit, x * Unit, (x + 1) * Unit, look, occlusion, light);
                }
            }
        }

        if (any)
        {
            MergeFlat(-1);
        }
    }

    /// <summary>Faces towards +X or -X (<paramref name="alongX"/>), or towards +Z or -Z, of one slice.</summary>
    private void Sides(int slice, bool alongX, int sign)
    {
        bool any = false;
        int forward = sign * (alongX ? StepX : StepZ), across = alongX ? StepZ : StepX;
        Span<int> occlusion = stackalloc int[4]; // bit 0: across, bit 1: up
        Span<byte> light = stackalloc byte[4];
        for (int y = 0; y < Size; y++)
        {
            for (int u = 0; u < Size; u++)
            {
                int at = alongX ? Index(slice, y, u) : Index(u, y, slice);
                _faces[u + (y * Size)].Set = false;
                if (!IsMine(at))
                {
                    continue;
                }

                int front = at + forward;
                int low = Height(front), high = Height(at);
                if (low >= high)
                {
                    continue;
                }

                VoxelAppearance look = _cells.Appearance[at];
                for (int k = 0; k < 4; k++)
                {
                    int beside = front + (Side(k & 1) * across);
                    bool upper = k >= 2;
                    occlusion[k] = look.Emissive ? SurfaceVertex.Open : upper ? UpperOcclusion(front, beside, high) : LowerOcclusion(front, beside, low);

                    // An edge inside the cell has only the light of this layer.
                    int next = upper ? (high == Unit ? StepY : 0) : (low == 0 ? -StepY : 0);
                    light[k] = Light(front, beside, front + next, beside + next);
                }

                if (!Keep(u + (y * Size), look, (y * Unit) + low, (y * Unit) + high, occlusion, light, ref any))
                {
                    EmitSide(alongX, sign, slice, u, u + 1, (y * Unit) + low, (y * Unit) + high, look, occlusion, light);
                }
            }
        }

        if (any)
        {
            MergeSides(slice, alongX, sign);
        }
    }

    /// <summary>The upper corner of a side: what stands beside it and what hangs over it.</summary>
    private int UpperOcclusion(int front, int beside, int high)
    {
        if (high < Unit)
        {
            int wall = _cells.Opaque[beside] ? Unit : Math.Max(0, Height(beside) - high);
            return Occlusion(wall, 0, wall);
        }

        return Occlusion(Full(beside), Height(front + StepY) > 0 ? Unit : 0, Height(beside + StepY) > 0 ? Unit : 0);
    }

    /// <summary>The lower corner of a side: what stands beside it and the ground in front of it.</summary>
    private int LowerOcclusion(int front, int beside, int low)
    {
        if (low > 0)
        {
            int height = Height(beside);
            int wall = height == Unit ? Unit : Math.Max(0, height - low);
            return Occlusion(wall, Unit, Math.Min(Unit, height * Unit / low));
        }

        return Occlusion(Height(beside), Height(front - StepY), Height(beside - StepY));
    }

    private static int Side(int bit) => (bit * 2) - 1;

    private int Full(int at) => _cells.Opaque[at] ? Unit : 0;

    /// <summary>How far a column stands out over a height inside its cell, at most one metre.</summary>
    private int Rise(int at, int rest)
    {
        int height = Height(at);
        int rise = Math.Max(0, height - rest);
        return rest > 0 && height == Unit ? Math.Min(Unit, rise + Height(at + StepY)) : rise;
    }

    /// <summary>From how much is solid at the two sides and in the corner, 0 to 256 each. For whole cells it is that of cubes.</summary>
    private static int Occlusion(int side, int otherSide, int corner)
    {
        int solid = side + otherSide + Math.Max(corner, Math.Min(side, otherSide));
        return SurfaceVertex.Open - (((solid * SurfaceVertex.Open / 3) + (Unit / 2)) / Unit);
    }

    /// <summary>Mean of the cells that are not full, sky and block light apart. A cell may be named twice.</summary>
    private byte Light(int a, int b, int c, int d)
    {
        int sky = 0, block = 0, count = 0;
        Add(a);
        Add(b);
        Add(c);
        Add(d);
        if (count == 0)
        {
            return _cells.Light[a];
        }

        int half = count / 2;
        return (byte)(((sky + half) / count) | (((block + half) / count) << 4));

        void Add(int at)
        {
            if (!_cells.Opaque[at])
            {
                byte light = _cells.Light[at];
                sky += light & 15;
                block += light >> 4;
                count++;
            }
        }
    }

    /// <summary>Remembers a face for merging. False if its corners differ, so that it has to stay alone.</summary>
    private bool Keep(int index, VoxelAppearance look, int low, int high, ReadOnlySpan<int> occlusion, ReadOnlySpan<byte> light, ref bool any)
    {
        for (int k = 1; k < 4; k++)
        {
            if (occlusion[k] != occlusion[0] || light[k] != light[0])
            {
                return false;
            }
        }

        _faces[index] = new Face { Set = true, Look = look, Low = low, High = high, Occlusion = (byte)occlusion[0], Light = light[0] };
        any = true;
        return true;
    }

    /// <summary>Joins tops or bottoms of the same height: u is z and v is x.</summary>
    private void MergeFlat(int sign)
    {
        for (int v = 0; v < Size; v++)
        {
            for (int u = 0; u < Size; u++)
            {
                Face face = _faces[u + (v * Size)];
                if (!face.Set)
                {
                    continue;
                }

                int width = Width(u, v, face);
                int rows = 1;
                while (v + rows < Size && RowIs(u, v + rows, width, face))
                {
                    rows++;
                }

                Clear(u, v, width, rows);
                EmitEven(1, sign, face.Low, u * Unit, (u + width) * Unit, v * Unit, (v + rows) * Unit, face);
            }
        }
    }

    /// <summary>Joins sides: u goes across and v up. A face goes on in the next layer if both reach the border between them.</summary>
    private void MergeSides(int slice, bool alongX, int sign)
    {
        Span<int> occlusion = stackalloc int[4];
        Span<byte> light = stackalloc byte[4];
        for (int v = 0; v < Size; v++)
        {
            for (int u = 0; u < Size; u++)
            {
                Face face = _faces[u + (v * Size)];
                if (!face.Set)
                {
                    continue;
                }

                int width = Width(u, v, face);
                int rows = 1, high = face.High;
                while (v + rows < Size && high == (v + rows) * Unit)
                {
                    Face next = face;
                    next.Low = high;
                    next.High = _faces[u + ((v + rows) * Size)].High;
                    if (!RowIs(u, v + rows, width, next))
                    {
                        break;
                    }

                    high = next.High;
                    rows++;
                }

                Clear(u, v, width, rows);
                occlusion.Fill(face.Occlusion);
                light.Fill(face.Light);
                EmitSide(alongX, sign, slice, u, u + width, face.Low, high, face.Look, occlusion, light);
            }
        }
    }

    private int Width(int u, int v, in Face face)
    {
        int width = 1;
        while (u + width < Size && _faces[u + width + (v * Size)].Matches(face))
        {
            width++;
        }

        return width;
    }

    private bool RowIs(int u, int v, int width, in Face face)
    {
        for (int i = 0; i < width; i++)
        {
            if (!_faces[u + i + (v * Size)].Matches(face))
            {
                return false;
            }
        }

        return true;
    }

    private void Clear(int u, int v, int width, int rows)
    {
        for (int row = 0; row < rows; row++)
        {
            for (int i = 0; i < width; i++)
            {
                _faces[u + i + ((v + row) * Size)].Set = false;
            }
        }
    }

    private void EmitEven(int axis, int sign, int plane, int u0, int u1, int v0, int v1, in Face face)
    {
        Span<int> occlusion = stackalloc int[4];
        Span<byte> light = stackalloc byte[4];
        occlusion.Fill(face.Occlusion);
        light.Fill(face.Light);
        Emit(axis, sign, plane, u0, u1, v0, v1, face.Look, occlusion, light);
    }

    private void EmitSide(bool alongX, int sign, int slice, int from, int to, int low, int high, VoxelAppearance look, Span<int> occlusion, Span<byte> light)
    {
        int plane = (slice + (sign > 0 ? 1 : 0)) * Unit;
        if (!alongX)
        {
            Emit(2, sign, plane, from * Unit, to * Unit, low, high, look, occlusion, light);
            return;
        }

        // The first direction of X faces is up.
        (occlusion[1], occlusion[2]) = (occlusion[2], occlusion[1]);
        (light[1], light[2]) = (light[2], light[1]);
        Emit(0, sign, plane, low, high, from * Unit, to * Unit, look, occlusion, light);
    }

    /// <summary>
    /// Adds a quad across an axis, with the overlap. u is the axis after it and v the one after that, in the cycle x, y, z. Corners are numbered
    /// u + 2 v, with 1 for the far end.
    /// </summary>
    private void Emit(int axis, int sign, int plane, int u0, int u1, int v0, int v1, VoxelAppearance look, ReadOnlySpan<int> occlusion, ReadOnlySpan<byte> light)
    {
        ReadOnlySpan<byte> order = sign > 0 ? [0, 1, 3, 2] : [0, 2, 3, 1];
        ushort layer = axis != 1 ? look.SideLayer : sign > 0 ? look.TopLayer : look.BottomLayer;

        // The quad is cut from its first to its third corner. That must not be the darker pair.
        int start = occlusion[order[0]] + occlusion[order[2]] < occlusion[order[1]] + occlusion[order[3]] ? 1 : 0;
        Span<SurfaceVertex> corners = stackalloc SurfaceVertex[4];
        for (int i = 0; i < 4; i++)
        {
            int k = order[(i + start) & 3];
            int u = (k & 1) == 0 ? u0 - Overlap : u1 + Overlap, v = k < 2 ? v0 - Overlap : v1 + Overlap;
            (int x, int y, int z) = axis switch { 0 => (plane, u, v), 1 => (v, plane, u), _ => (u, v, plane) };
            int normal = sign * 127;
            corners[i] = new SurfaceVertex(x, y, z, axis == 0 ? normal : 0, axis == 1 ? normal : 0, axis == 2 ? normal : 0,
                layer, light[k], occlusion[k], look.Tint, emissive: look.Emissive);
        }

        _output.Quad(in corners[0], in corners[1], in corners[2], in corners[3]);
    }

    /// <summary>A face whose four corners are equal.</summary>
    private struct Face
    {
        public VoxelAppearance Look;
        public int Low, High;
        public byte Occlusion, Light;
        public bool Set;

        public readonly bool Matches(in Face other) =>
            Set && Low == other.Low && High == other.High && Occlusion == other.Occlusion && Light == other.Light && Look == other.Look;
    }
}
