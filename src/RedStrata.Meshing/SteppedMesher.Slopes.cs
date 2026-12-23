using System;
using System.Numerics;
using RedStrata.World.Voxels;

namespace RedStrata.Meshing;

/// <content>
/// Smooth land: every cell whose shape may differ from a step, and every stepped cell beside one. One quad per top and wall, because no two
/// of them are alike. Flat smooth land goes the way of the stepped one, which merges it.
/// </content>
public sealed partial class SteppedMesher
{
    private const int Dim = SectionInput.Dim;
    private const int Rows = SectionInput.SmoothDimY; // of cells along x, one above the other
    private const int LandY = SectionInput.SmoothStepY, LandZ = SectionInput.SmoothStepZ; // steps in SectionInput.Smooth

    // An apron falls more steeply than any land, so the land next to it hides it.
    private const int ApronFall = 3;

    private readonly bool[] _isSlope = new bool[SectionInput.Count];
    private readonly Corner[] _corners = new Corner[(Size + 1) * (Size + 1)]; // those that four cells have in common, by x + 17 z

    // One bit per cell along x, for each row of SectionInput.Smooth: y + 20 z.
    private readonly uint[] _part = new uint[Rows * Dim], _full = new uint[Rows * Dim], _smooth = new uint[Rows * Dim];

    /// <summary>Draws the tops and sides of all cells that need it, and marks them.</summary>
    /// <returns>False if there are none.</returns>
    private bool Slopes()
    {
        ReadOnlySpan<SmoothCell> cells = _cells.Smooth;
        if (!FindRows(cells))
        {
            return false; // whole metres are cliffs or flat
        }

        Array.Clear(_isSlope);
        Array.Clear(_corners);
        Span<SmoothCell> block = stackalloc SmoothCell[SmoothLand.BlockCells];
        bool any = false;
        for (int z = 0; z < Size; z++)
        {
            uint done = 0; // cells below a slope that covers them, by x + 1
            for (int y = Size - 1; y >= 0; y--)
            {
                int row = y + SmoothLand.ReachY + ((z + 1) * Rows);
                uint covered = done;
                done = 0;
                uint bits = Around(_part, row) & Around(_smooth, row) & ~Buried(row) & 0x1FFFE;
                for (; bits != 0; bits &= bits - 1)
                {
                    int x = BitOperations.TrailingZeroCount(bits) - 1, at = Index(x, y, z), land = SectionInput.SmoothIndex(x, y, z);
                    if (!IsSurface(at) || IsPlain(cells, land))
                    {
                        continue;
                    }

                    any = _isSlope[at] = true;
                    if ((covered >> (x + 1) & 1) == 0 && Slope(x, y, z, at, land, block))
                    {
                        done |= 2u << x;
                    }
                }
            }
        }

        return any;
    }

    /// <returns>False if no cell is partly filled.</returns>
    private bool FindRows(ReadOnlySpan<SmoothCell> cells)
    {
        uint any = 0;
        for (int row = 0; row < _part.Length; row++)
        {
            uint part = 0, full = 0, smooth = 0;
            for (int x = 0; x < Dim; x++)
            {
                SmoothCell cell = cells[(row * Dim) + x];
                int height = cell.Height;
                part |= (height & (Unit - 1)) != 0 ? 1u << x : 0;
                full |= cell.HidingHeight == Unit ? 1u << x : 0;
                smooth |= cell.IsSmooth ? 1u << x : 0;
            }

            (_part[row], _full[row], _smooth[row]) = (part, full, smooth);
            any |= part;
        }

        return any != 0;
    }

    /// <summary>
    /// One of the 27 cells around has the bit. That is enough, though a corner may depend on cells two layers away: between whole metres and those
    /// lies always a partly filled cell that is nearer.
    /// </summary>
    private static uint Around(uint[] rows, int row)
    {
        uint bits = rows[row - Rows - 1] | rows[row - Rows] | rows[row - Rows + 1] | rows[row - 1] | rows[row] | rows[row + 1]
            | rows[row + Rows - 1] | rows[row + Rows] | rows[row + Rows + 1];
        return bits | (bits << 1) | (bits >> 1);
    }

    /// <summary>The cell and the four beside it are full, and so are the cells above these five. Then nothing of it can be seen from above or from a side.</summary>
    private uint Buried(int row)
    {
        uint here = _full[row] & _full[row + 1];
        return here & (here << 1) & (here >> 1) & _full[row - Rows] & _full[row - Rows + 1] & _full[row + Rows] & _full[row + Rows + 1];
    }

    /// <summary>Smooth land of one height with nothing on it, together with the eight cells around it.</summary>
    private static bool IsPlain(ReadOnlySpan<SmoothCell> cells, int land)
    {
        SmoothCell cell = cells[land];
        if (!cell.IsSmooth || cell.Height == Unit)
        {
            return false;
        }

        for (int z = -LandZ; z <= LandZ; z += LandZ)
        {
            for (int at = land + z - 1; at <= land + z + 1; at++)
            {
                if (cells[at] != cell || !cells[at + LandY].IsOpen || cells[at - LandY].HidingHeight != Unit)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <returns>True if nothing of the cell below can be seen.</returns>
    private bool Slope(int x, int y, int z, int at, int land, Span<SmoothCell> block)
    {
        ReadOnlySpan<SmoothCell> cells = _cells.Smooth;
        SmoothCell cell = cells[land];
        Span<Corner> corners = stackalloc Corner[4]; // x + 2 z
        LandShape shape;
        bool hasBlock = false;
        uint walls = 0;
        if (cell.IsSmooth && (cell.Height < Unit || cells[land + LandY].IsOpen))
        {
            int floor = y * Unit, top = floor + cell.Height, whole = 0, above = 0;
            for (int i = 0; i < 4; i++)
            {
                ref Corner shared = ref _corners[x + (i & 1) + ((Size + 1) * (z + (i >> 1)))];
                if (shared.IsWhole && shared.TopOf(3 ^ i) == top)
                {
                    corners[i] = shared;
                }
                else
                {
                    if (!hasBlock)
                    {
                        SmoothLand.Copy(cells, land, LandY, LandZ, block);
                        hasBlock = true;
                    }

                    corners[i] = CornerOf(i, y, at, land, block);
                    if (corners[i].IsWhole)
                    {
                        shared = corners[i];
                    }
                }

                whole |= corners[i].IsWhole ? 1 << i : 0;
                above |= corners[i].Height > floor ? 1 << i : 0;
            }

            shape = new LandShape((short)(corners[0].Height - floor), (short)(corners[1].Height - floor), (short)(corners[2].Height - floor), (short)(corners[3].Height - floor), HasTop: true);
            walls = whole == 15 ? 0 : Walls(x, y, z, at, land, shape, whole, hasBlock, block);
            Top(x, y, z, _cells.Appearance[at], corners, shape, walls);
            return (whole & above) == 15 && Covers(land, floor, corners);
        }

        SmoothLand.Copy(cells, land, LandY, LandZ, block);
        shape = SmoothLand.Shape(block);
        walls = Walls(x, y, z, at, land, shape, 0, hasBlock: true, block);
        if (shape.HasTop)
        {
            for (int i = 0; i < 4; i++)
            {
                corners[i] = CornerOf(i, y, at, land, block);
            }

            Top(x, y, z, _cells.Appearance[at], corners, shape, walls);
        }

        return false;
    }

    /// <param name="x">Of the cell.</param>
    /// <param name="y">Of the cell.</param>
    /// <param name="z">Of the cell.</param>
    /// <param name="at">Its place in the input.</param>
    /// <param name="land">Its place in the smooth cells.</param>
    /// <param name="shape">Its shape.</param>
    /// <param name="whole">The corners that it has in common with all three cells there, as bits.</param>
    /// <param name="hasBlock">The block is filled.</param>
    /// <param name="block">Around the cell.</param>
    /// <returns>The edges of the top with a wall below them, as bits.</returns>
    private uint Walls(int x, int y, int z, int at, int land, in LandShape shape, int whole, bool hasBlock, Span<SmoothCell> block)
    {
        uint walls = 0;
        for (int side = 0; side < 4; side++)
        {
            if ((whole >> CornerOrder[side] & whole >> CornerOrder[(side + 1) & 3] & 1) != 0)
            {
                continue; // the land beside it has the same edge
            }

            if (!hasBlock)
            {
                SmoothLand.Copy(_cells.Smooth, land, LandY, LandZ, block);
                hasBlock = true;
            }

            (int sideX, int sideZ) = side switch { 0 => (-1, 0), 1 => (0, 1), 2 => (1, 0), _ => (0, -1) }; // the edges of a top in their order
            if (SmoothLand.TryGetSide(block, shape, sideX, sideZ, out LandSide wall))
            {
                Wall(x, y, z, at, land, _cells.Appearance[at], sideX, sideZ, wall);
                walls |= 1u << side;
            }
        }

        return walls;
    }

    /// <summary>
    /// The land goes on with the same edges on all sides, above the floor of the cell. Then the cell below shows only where one beside that is not
    /// full, unless the land there ends in it.
    /// </summary>
    private bool Covers(int land, int floor, ReadOnlySpan<Corner> corners)
    {
        ReadOnlySpan<SmoothCell> cells = _cells.Smooth;
        land -= LandY;
        return (cells[land - 1].HidingHeight == Unit || corners[0].TopOf(2) <= floor) && (cells[land + 1].HidingHeight == Unit || corners[1].TopOf(3) <= floor)
            && (cells[land - LandZ].HidingHeight == Unit || corners[0].TopOf(1) <= floor) && (cells[land + LandZ].HidingHeight == Unit || corners[2].TopOf(3) <= floor);
    }

    /// <summary>The corner x + 2 z of a top.</summary>
    private Corner CornerOf(int place, int y, int at, int land, ReadOnlySpan<SmoothCell> block)
    {
        int cx = place & 1, cz = place >> 1, own = 3 ^ place;
        Span<int> tops = stackalloc int[4];
        LandCorner corner = SmoothLand.CornerOf(block, cx, cz, tops);

        // The rise is twice that of a metre, in 1/256 m.
        int height = corner.Height, riseX = corner.RiseX, riseZ = corner.RiseZ;
        double scale = 127 / Math.Sqrt(((double)riseX * riseX) + ((double)riseZ * riseZ) + (4.0 * Unit * Unit));

        // The layer of cells just above the corner. All cells that share the corner look into the same one.
        int layer = height >> 8, rest = height & (Unit - 1);
        int layerLand = land + (layer * LandY), landA = layerLand + Side(cx), landB = layerLand + (Side(cz) * LandZ), landCorner = landA + landB - layerLand;
        int front = at + (layer * StepY), a = front + (Side(cx) * StepX), b = front + (Side(cz) * StepZ), diagonal = a + b - front;
        bool alone = corner.Columns == 1 << own;
        bool seesNext = alone || ((y + layer) & (Size - 1)) != 0; // cells of the section below do not see the layer above the lowest one of this section
        int riseA = Rise(a, landA, rest, (corner.Columns >> (own ^ 1) & 1) != 0, seesNext);
        int riseB = Rise(b, landB, rest, (corner.Columns >> (own ^ 2) & 1) != 0, seesNext);
        int riseCorner = Rise(diagonal, landCorner, rest, (corner.Columns >> place & 1) != 0, seesNext);
        int occlusion = alone ? Occlusion(riseA, riseB, riseCorner)
            : Occlusion(riseA, riseB, riseCorner, Rise(front, layerLand, rest, joins: true, seesNext));
        int floor = y * Unit;
        return new Corner(floor + height, floor + tops[0], floor + tops[1], floor + tops[2], floor + tops[3], corner.Columns, corner.IsWhole,
            (sbyte)Math.Round(-riseX * scale), (sbyte)Math.Round(2 * Unit * scale), (sbyte)Math.Round(-riseZ * scale), Light(front, a, b, diagonal), (byte)occlusion);
    }

    private void Top(int x, int y, int z, VoxelAppearance look, ReadOnlySpan<Corner> land, in LandShape shape, uint walls)
    {
        ReadOnlySpan<byte> order = CornerOrder;
        Span<SurfaceVertex> corners = stackalloc SurfaceVertex[4];
        for (int i = 0; i < 4; i++)
        {
            int cx = order[i] & 1, cz = order[i] >> 1;
            ref readonly Corner c = ref land[order[i]];
            corners[i] = new SurfaceVertex((x + cx) * Unit, (y * Unit) + shape.At(cx, cz), (z + cz) * Unit, c.NormalX, c.NormalY, c.NormalZ,
                look.TopLayer, c.Light, look.Emissive ? SurfaceVertex.Open : c.Occlusion, look.Tint, emissive: look.Emissive);
        }

        // Cut where the rule says. A flat top may be cut across the lighter pair, as a stepped one.
        int start = shape.IsFlat ? (corners[0].Occlusion + corners[2].Occlusion < corners[1].Occlusion + corners[3].Occlusion ? 1 : 0)
            : shape.SplitsFromLowCorner ? 0 : 1;
        _output.Quad(in corners[start], in corners[start + 1], in corners[start + 2], in corners[(start + 3) & 3]);
        if (Overlap == 0)
        {
            return;
        }

        // Neighbours of one piece of land have the same corners, so nothing shows between them. Where that is not so, a narrow strip goes on
        // under the land beside. Over a wall of this cell it is level, as the top of a step, because there it can be seen.
        for (int i = 0; i < 4; i++)
        {
            int from = order[i], to = order[(i + 1) & 3];
            int outX = from == 0 && to == 2 ? -1 : from == 3 ? 1 : 0, outZ = outX != 0 ? 0 : from == 2 ? 1 : -1;
            bool border = outX != 0 ? (uint)(x + outX) >= Size : (uint)(z + outZ) >= Size;
            int beside = outX != 0 ? 1 : 2; // the side of a corner where the column beside lies, from that of this one
            bool shared = (land[from].Columns >> (3 ^ from ^ beside) & land[to].Columns >> (3 ^ to ^ beside) & 1) != 0;
            bool overWall = (walls >> i & 1) != 0;
            if (overWall || border || !shared)
            {
                ref readonly SurfaceVertex a = ref corners[i], b = ref corners[(i + 1) & 3];
                int fall = overWall ? 0 : ApronFall * Overlap;
                _output.Quad(in b, in a, Moved(a, outX * Overlap, -fall, outZ * Overlap), Moved(b, outX * Overlap, -fall, outZ * Overlap));
            }
        }
    }

    /// <summary>The corners x + 2 z of a top, counter-clockwise from above.</summary>
    private static ReadOnlySpan<byte> CornerOrder => [0, 2, 3, 1];

    /// <summary>
    /// The land at a corner of a top. Heights count from the floor of the section. The cell with the corner x + 2 z lies on side 3 - corner of it.
    /// </summary>
    /// <param name="Height">Of the corner.</param>
    /// <param name="Top0">Height of the column on side 0, if it is one of the columns.</param>
    /// <param name="Top1">On side 1.</param>
    /// <param name="Top2">On side 2.</param>
    /// <param name="Top3">On side 3.</param>
    /// <param name="Columns">Those that make one piece of land here, a bit for each side.</param>
    /// <param name="IsWhole">All four do, the corner is the same for all, and the land is full below them.</param>
    /// <param name="NormalX">Of the land.</param>
    /// <param name="NormalY">Of the land.</param>
    /// <param name="NormalZ">Of the land.</param>
    /// <param name="Light">As in a vertex.</param>
    /// <param name="Occlusion">As in a vertex.</param>
    private readonly record struct Corner(int Height, int Top0, int Top1, int Top2, int Top3, int Columns, bool IsWhole,
        sbyte NormalX, sbyte NormalY, sbyte NormalZ, byte Light, byte Occlusion)
    {
        public int TopOf(int side) => side switch { 0 => Top0, 1 => Top1, 2 => Top2, _ => Top3 };
    }

    private static SurfaceVertex Moved(in SurfaceVertex v, int x, int y, int z) => new(v.X + x, v.Y + y, v.Z + z,
        v.NormalX, v.NormalY, v.NormalZ, v.Layer, v.Light, v.Occlusion, v.Tint, emissive: v.Emissive);

    /// <summary>
    /// How far a column stands out over a corner, at most one metre. Land that joins at the corner does not. What is not known to all cells that
    /// share the corner is left out, or its light would not be the same in all of them.
    /// </summary>
    private int Rise(int at, int land, int rest, bool joins, bool seesNext)
    {
        ReadOnlySpan<SmoothCell> cells = _cells.Smooth;
        if (!joins || !cells[land].IsSmooth)
        {
            int height = Height(at);
            int rise = Math.Max(0, height - rest);
            return rest == 0 || height < Unit ? rise : !seesNext ? Unit : joins && cells[land + LandY].IsSmooth ? rise : Math.Min(Unit, rise + Height(at + StepY));
        }

        // A block on land.
        return rest == 0 || !seesNext || cells[land + LandY].IsSmooth ? 0 : Math.Min(rest, Height(at + StepY));
    }

    /// <summary>As the other one, but the fourth column may hold a block over a gap. All four see the same. Without that block it is the same rule.</summary>
    private static int Occlusion(int side, int otherSide, int corner, int own)
    {
        int extra = Math.Max(0, Math.Min(side, otherSide) - corner - own) + Math.Max(0, Math.Min(corner, own) - side - otherSide);
        int solid = Math.Min(3 * Unit, side + otherSide + corner + own + extra);
        return SurfaceVertex.Open - (((solid * SurfaceVertex.Open / 3) + (Unit / 2)) / Unit);
    }

    private void Wall(int x, int y, int z, int at, int land, VoxelAppearance look, int sideX, int sideZ, in LandSide wall)
    {
        bool alongX = sideX != 0;
        int sign = sideX + sideZ, forward = alongX ? sideX * StepX : sideZ * StepZ, across = alongX ? StepZ : StepX;
        Span<SurfaceVertex> corners = stackalloc SurfaceVertex[4];
        ReadOnlySpan<byte> order = alongX == sign > 0 ? [0, 2, 3, 1] : [0, 1, 3, 2]; // along the side + 2 up
        for (int i = 0; i < 4; i++)
        {
            int end = order[i] & 1;
            bool upper = order[i] > 1;
            int height = upper ? (end == 0 ? wall.HighA : wall.HighB) : end == 0 ? wall.LowA : wall.LowB;

            // The upper end of a cell and the lower one belong to it, as for a step.
            int layer = upper ? (height - 1) >> 8 : height >> 8;
            int front = at + forward + (layer * StepY), beside = front + (Side(end) * across), rest = height - (layer * Unit);
            int occlusion = look.Emissive ? SurfaceVertex.Open : WallOcclusion(land + (alongX ? sideX : sideZ * LandZ), Side(end) * (alongX ? LandZ : 1), height);
            int next = upper ? (rest == Unit ? StepY : 0) : rest == 0 ? -StepY : 0;
            byte light = Light(front, beside, front + next, beside + next);

            // Larger on all sides, along its own edges.
            int along = (end * Unit) + (Side(end) * Overlap), up = height;
            if (Overlap != 0)
            {
                int fall = end == 0 ? (upper ? wall.HighA - wall.HighB : wall.LowA - wall.LowB) : upper ? wall.HighB - wall.HighA : wall.LowB - wall.LowA;
                up += upper ? Overlap - (-fall >> 8) : (fall >> 8) - Overlap;
            }

            int plane = sign > 0 ? Unit : 0;
            corners[i] = new SurfaceVertex((x * Unit) + (alongX ? plane : along), (y * Unit) + up, (z * Unit) + (alongX ? along : plane),
                sideX * 127, 0, sideZ * 127, look.SideLayer, light, occlusion, look.Tint, emissive: look.Emissive);
        }

        int start = corners[0].Occlusion + corners[2].Occlusion < corners[1].Occlusion + corners[3].Occlusion ? 1 : 0;
        _output.Quad(in corners[start], in corners[start + 1], in corners[start + 2], in corners[(start + 3) & 3]);
    }

    /// <summary>
    /// At a point on an upright edge: what is solid in the two columns in front of it, from 1 m below to 1 m above. Around whole cells it gives
    /// what cubes have. It depends on the point only, so the shade goes on from cell to cell along a cliff and up it.
    /// </summary>
    private int WallOcclusion(int front, int beside, int height)
    {
        int rest = height & (Unit - 1);
        front += (height >> 8) * LandY;
        beside += front;
        return Occlusion(Below(front, rest), Above(beside, rest), Below(beside, rest), Above(front, rest));
    }

    /// <summary>How much of the metre below a height in a cell is solid.</summary>
    private int Below(int land, int rest) =>
        Math.Max(0, _cells.Smooth![land - LandY].HidingHeight - rest) + Math.Min(rest, _cells.Smooth[land].HidingHeight);

    /// <summary>And of the metre above it.</summary>
    private int Above(int land, int rest) =>
        Math.Max(0, _cells.Smooth![land].HidingHeight - rest) + Math.Min(rest, _cells.Smooth[land + LandY].HidingHeight);
}
