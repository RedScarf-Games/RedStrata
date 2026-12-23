using System;
using RedStrata.Core.Mathematics;

namespace RedStrata.World.Voxels;

/// <summary>
/// What the rule of <see cref="SmoothLand"/> has to know of a cell: how high it is solid, and whether it is smooth land. 2 bytes, so
/// that a mesher can keep one for each cell of its input. The default is an open cell.
/// </summary>
public readonly record struct SmoothCell
{
    private const int HeightMask = 0x1FF, SmoothBit = 0x200, SeeThroughBit = 0x400;

    private readonly ushort _bits;

    private SmoothCell(int bits) => _bits = (ushort)bits;

    /// <summary>Solid part from below in 1/256 m, 0 to 256.</summary>
    public int Height => _bits & HeightMask;

    /// <summary>Terrain of a <see cref="MaterialFlags.Smooth"/> material. A block made of such a material is not.</summary>
    public bool IsSmooth => (_bits & SmoothBit) != 0;

    /// <summary>Nothing solid: air, fluid, plants.</summary>
    public bool IsOpen => _bits == 0;

    /// <summary>Solid part that hides what is behind it, 0 to 256. That of glass is 0.</summary>
    public int HidingHeight => (_bits & SeeThroughBit) != 0 ? 0 : Height;

    /// <summary>
    /// Takes it from a cell of the world. Solid is what has the flag Solid, Opaque or Layered. Objects do not count: the land under
    /// and around a building keeps its shape.
    /// </summary>
    public static SmoothCell Of(in CellInfo cell, MaterialRegistry materials)
    {
        ArgumentNullException.ThrowIfNull(materials);
        if (cell.Material.IsAir || !materials.Contains(cell.Material)) return default;
        MaterialFlags flags = materials.Material(cell.Material).Flags;
        if ((flags & (MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Layered)) == MaterialFlags.None) return default;
        int height = cell.Fill == 0 ? SmoothLand.Unit : cell.Fill;
        if ((flags & MaterialFlags.Smooth) != MaterialFlags.None && cell.Block.IsNone) return new SmoothCell(height | SmoothBit);
        return new SmoothCell((flags & (MaterialFlags.Opaque | MaterialFlags.Layered)) == MaterialFlags.None ? height | SeeThroughBit : height);
    }
}

/// <summary>
/// The solid body of one cell: from its floor up to the four corners, in 1/256 m above the floor. H01 is the corner with the lower x
/// and the higher z.
/// </summary>
/// <remarks>
/// The corners of a top can lie above the cell, up to 511, or below its floor, down to -255. In the second case the cell below, which is
/// full, is lower by as much, and the two bodies meet in one line.
/// </remarks>
/// <param name="H00">Corner (x, z).</param>
/// <param name="H10">Corner (x + 1, z).</param>
/// <param name="H01">Corner (x, z + 1).</param>
/// <param name="H11">Corner (x + 1, z + 1).</param>
/// <param name="HasTop">The top can be seen, unless a neighbour hides it. False inside the land and under an opaque block.</param>
public readonly record struct LandShape(short H00, short H10, short H01, short H11, bool HasTop)
{
    /// <summary>All corners are equally high.</summary>
    public bool IsFlat => H00 == H10 && H00 == H01 && H00 == H11;

    /// <summary>
    /// The edge between the two triangles of the top: from (x, z) to (x + 1, z + 1) if true, else from (x + 1, z) to (x, z + 1). It
    /// joins the two opposite corners whose heights differ less, the first pair when both differ the same.
    /// </summary>
    public bool SplitsFromLowCorner => Math.Abs(H00 - H11) <= Math.Abs(H10 - H01);

    /// <summary>Height of a corner; the arguments are 0 or 1.</summary>
    public int At(int cornerX, int cornerZ) => cornerX == 0 ? (cornerZ == 0 ? H00 : H01) : cornerZ == 0 ? H10 : H11;

    /// <summary>
    /// Height of the triangles in 1/256 m above the floor of the cell at a point of the cell, 0 to 1 on both axes. The corners are met
    /// exactly, and on an edge both cells give the same, up to rounding, if they have the same corners there.
    /// </summary>
    public double HeightAt(double x, double z)
    {
        if (SplitsFromLowCorner)
        {
            return x >= z
                ? H00 + ((H10 - H00) * x) + ((H11 - H10) * z)
                : H00 + ((H01 - H00) * z) + ((H11 - H01) * x);
        }

        return x + z <= 1
            ? H00 + ((H10 - H00) * x) + ((H01 - H00) * z)
            : H11 + ((H01 - H11) * (1 - x)) + ((H10 - H11) * (1 - z));
    }
}

/// <summary>
/// The upright side of a <see cref="LandShape"/> between two corners, in 1/256 m above the floor of the cell. A is the corner with the lower
/// x or z. The side is a quad, or a triangle when one end has no height. It can go a little beyond the cell above and below.
/// </summary>
public readonly record struct LandSide(short HighA, short HighB, short LowA, short LowB);

/// <summary>The land at a corner of a top, see <see cref="SmoothLand.CornerOf"/>. Heights are in 1/256 m.</summary>
/// <param name="Height">Above the floor of the cell, as in its <see cref="LandShape"/>.</param>
/// <param name="RiseX">Twice the rise towards x + 1, per metre. The normal is (-RiseX, 512, -RiseZ).</param>
/// <param name="RiseZ">Twice the rise towards z + 1.</param>
/// <param name="Columns">The columns of the group, a bit for each side of the corner, x + 2z. One bit: the cell is alone there.</param>
/// <param name="IsWhole">
/// All four columns are joined, open above and full below, and each of the four cells gets this corner. False too when the block does not show it.
/// </param>
public readonly record struct LandCorner(short Height, short RiseX, short RiseZ, byte Columns, bool IsWhole);

/// <summary>
/// The one rule for the surface of <see cref="MaterialFlags.Smooth"/> land. Meshes, rays and bodies all take the shape of a cell from
/// here, so they agree to 1/256 m. It is pure integer arithmetic.
/// </summary>
/// <remarks>
/// <para>
/// It reads the cell, one cell around it to the sides and two up and down, the <em>block</em>, and nothing else. A mesher that knows that much
/// around its section therefore gets what the world gets, and an edit changes nothing further away. Get the block from
/// <see cref="Copy"/> or <see cref="VoxelWorld.CopySmoothCells"/>, call <see cref="Shape"/>, then <see cref="TryGetSide"/> for each of
/// the four sides.
/// </para>
/// <para><b>Top.</b> A smooth cell without smooth land in the cell above. Each column can have several, a cave floor is one too.</para>
/// <para>
/// <b>Corner.</b> The tops of two columns with a common side are joined if they differ by <em>less</em> than 1 m. Around a corner the
/// joined tops make groups. All cells of a group have the mean of its tops there, rounded to 1/256 m, and between two groups is a cliff.
/// </para>
/// <list type="bullet">
/// <item><b>Four in a ring</b>, all sides joined, are one group, though two at a diagonal can differ by almost 2 m. That is all of a hill
/// whose cells rise by less than 1 m each. The mean is still less than 1 m from each of the four.</item>
/// <item><b>A row</b> of two to four, with a cliff between its ends, is the rim of a pit for example. It is cut where two columns that are two
/// steps apart differ by 1 m or more: at the larger of the two steps, or at the lower one if both are equal. So here too the mean is less
/// than 1 m from each top.</item>
/// <item>A corner lies less than 1 m above or below the top of its cell, so it can lie in the cell above or below.</item>
/// <item>A step of exactly 1 m is a cliff, so land in steps of whole metres stays stepped.</item>
/// <item><b>Blocks, stone, stepped land and air</b> beside it do not count: the land runs up to them, and ends above them, as if they
/// were not there. A chunk that is not loaded counts with what the voxel world says about it, which is generated land; when the stored
/// one comes, the cells at the border get their final shape.</item>
/// <item><b>Caves.</b> Two tops in different layers are joined only if the cell under the higher one is full and the cell above the lower
/// one is open. So the roof of a tunnel never joins with lower land; the floor of the tunnel joins with the land in front of it.
/// Glass under the land counts as a gap.</item>
/// <item><b>A block on the land.</b> A full cell under something solid is flat, or the block would stand over a gap. It still
/// counts for its neighbours. On a cell that is not full the block floats, as on stepped land, and the land under it has its normal
/// shape.</item>
/// <item><b>Stone under the land.</b> A corner never goes below the floor of the cell if the cell below is not full smooth land, or the
/// stone would stick out. Smooth land should be two cells thick, or lie on a smooth material.</item>
/// </list>
/// <para>
/// <b>Why two cells up and down are enough.</b> Count the heights from the floor of the cell, so its top is 1 to 256. A joined neighbour is
/// below 512, and what is joined with that one is below 768, or in the second cell above. A full cell there, which may go on higher, ends at
/// 768 at least and is too far from everything below 512. In a row, two columns that are two steps apart differ by less than 256, so the
/// third is below 512 as well and the fourth below 768. Downwards it is the same. A cell that asks for the edge of the column beside it, whose
/// top is one layer above or below, misses only what does not change the part of that edge at its own height.
/// </para>
/// <para>
/// <b>Sides.</b> The higher cell draws the wall down to the lower one. That is <see cref="TryGetSide"/>, asked of every smooth and
/// stepped cell of the column, also of those inside it. A cube draws its own faces, and must do so next to a smooth top even if
/// that cell is full, because its edges may be lower than 1 m.
/// </para>
/// </remarks>
public static class SmoothLand
{
    /// <summary>Units per metre.</summary>
    public const int Unit = 256;

    /// <summary>Cells of a block: 3 on x and z, 5 on y.</summary>
    public const int BlockCells = 45;

    /// <summary>How far a block reaches above and below its cell, in cells. To the sides it is 1.</summary>
    public const int ReachY = 2;

    private const int Up = 3, Across = 15;
    private const int Middle = 1 + (ReachY * Up) + Across;

    /// <summary>In place of a height: no column that counts.</summary>
    private const int None = int.MinValue;

    /// <summary>Above everything that a cell can show.</summary>
    private const int Far = 2 * Unit;

    /// <summary>Place in a block, counted from the cell in the middle: x and z from -1 to 1, y from -<see cref="ReachY"/> to <see cref="ReachY"/>.</summary>
    public static int Index(int x, int y, int z) => Middle + x + (y * Up) + (z * Across);

    /// <summary>
    /// Copies the block around a cell out of a larger array in which x goes in steps of 1. All its cells must be in it, also the two
    /// layers above and below.
    /// </summary>
    /// <param name="cells">The array.</param>
    /// <param name="at">Place of the cell in the middle.</param>
    /// <param name="stepY">Places from a cell to the one above.</param>
    /// <param name="stepZ">Places from a cell to the next z.</param>
    /// <param name="block">Gets <see cref="BlockCells"/> cells.</param>
    public static void Copy(ReadOnlySpan<SmoothCell> cells, int at, int stepY, int stepZ, Span<SmoothCell> block)
    {
        block = block[..BlockCells];
        int to = 0;
        for (int z = -1; z <= 1; z++)
        {
            int from = at - 1 - (ReachY * stepY) + (z * stepZ);
            for (int y = 0; y < (2 * ReachY) + 1; y++)
            {
                ReadOnlySpan<SmoothCell> row = cells.Slice(from, 3);
                block[to + 2] = row[2];
                block[to + 1] = row[1];
                block[to] = row[0];
                to += 3;
                from += stepY;
            }
        }
    }

    /// <summary>
    /// The body of the cell in the middle of a block. Also right for cells that are not smooth: such a cell is flat, at its
    /// <see cref="SmoothCell.HidingHeight"/>.
    /// </summary>
    public static LandShape Shape(ReadOnlySpan<SmoothCell> block)
    {
        block = block[..BlockCells];
        SmoothCell cell = block[Middle], above = block[Middle + Up];
        if (!cell.IsSmooth) return Flat(cell.HidingHeight, cell.HidingHeight is > 0 and < Unit || (cell.HidingHeight == Unit && above.HidingHeight == 0));
        if (above.IsSmooth && cell.Height == Unit)
        {
            if (above.Height == Unit) return Flat(Unit, hasTop: false);

            // The top is in the cell above. Where it goes below that cell, this one ends with it.
            return new LandShape(
                (short)(Unit + Math.Min(0, Corner(block, 0, 1, 0, 0, 0))),
                (short)(Unit + Math.Min(0, Corner(block, 0, 1, 0, 1, 0))),
                (short)(Unit + Math.Min(0, Corner(block, 0, 1, 0, 0, 1))),
                (short)(Unit + Math.Min(0, Corner(block, 0, 1, 0, 1, 1))),
                HasTop: false);
        }

        if (cell.Height == Unit && !above.IsOpen) return Flat(Unit, above.HidingHeight == 0);

        return new LandShape(
            (short)Corner(block, 0, 0, 0, 0, 0),
            (short)Corner(block, 0, 0, 0, 1, 0),
            (short)Corner(block, 0, 0, 0, 0, 1),
            (short)Corner(block, 0, 0, 0, 1, 1),
            HasTop: true);
    }

    /// <summary>
    /// The wall that a cell shows towards one side: from the edge of its body down to the land beside it. False when there is none.
    /// </summary>
    /// <param name="block">The block around the cell.</param>
    /// <param name="shape">Its <see cref="Shape"/>.</param>
    /// <param name="x">Side: -1 or 1, and <paramref name="z"/> 0.</param>
    /// <param name="z">Side: -1 or 1, and <paramref name="x"/> 0.</param>
    /// <param name="side">
    /// The wall. Where the edges cross, or the edge beside goes through the floor of the cell, a part of the wall lies inside the
    /// land beside it and cannot be seen.
    /// </param>
    public static bool TryGetSide(ReadOnlySpan<SmoothCell> block, in LandShape shape, int x, int z, out LandSide side)
    {
        block = block[..BlockCells];
        if (Math.Abs(x) + Math.Abs(z) != 1) throw new ArgumentException("A side has one axis.");

        // The corners of the edge: (ax, az) and (bx, bz).
        int ax = x > 0 ? 1 : 0, az = z > 0 ? 1 : 0;
        int bx = x == 0 ? 1 : ax, bz = z == 0 ? 1 : az;
        int highA = shape.At(ax, az), highB = shape.At(bx, bz);

        // Where the top goes below the floor, the cell below ends in the same line.
        int lowA = Math.Min(0, highA), lowB = Math.Min(0, highB);
        if (highA <= 0 && highB <= 0)
        {
            side = default;
            return false;
        }

        // Anything beside it that floats shows the part below the floor.
        int beside = Index(x, 0, z);
        bool shows = (lowA < 0 || lowB < 0) && block[beside].HidingHeight > 0 && block[beside - Up].HidingHeight < Unit;
        if (!shows)
        {
            // The same two corners, seen from the column beside.
            int besideA = Beside(block, x, z, x == 0 ? 0 : 1 - ax, z == 0 ? 0 : 1 - az);
            int besideB = Beside(block, x, z, x == 0 ? 1 : 1 - bx, z == 0 ? 1 : 1 - bz);

            // An edge that leaves the cell downwards would take the wall into the cell below, so the wall ends at the floor then.
            if (besideA >= lowA && besideB >= lowB) (lowA, lowB) = (besideA, besideB);
        }

        lowA = Math.Min(highA, lowA);
        lowB = Math.Min(highB, lowB);
        side = new LandSide((short)highA, (short)highB, (short)lowA, (short)lowB);
        return highA > lowA || highB > lowB;
    }

    /// <summary>
    /// The land at a corner of a visible top: its height there and how it rises, both from the group of columns that the cell has there. All
    /// cells of a group get the same rise, so normals made from it have no seam, not even between two sections.
    /// </summary>
    /// <remarks>
    /// A group has up to four columns, see <see cref="SmoothLand"/>. With three, the fourth continues their plane. With two the land is level
    /// across them. A cell that is alone at the corner is level, and so is one with a flat top by rule.
    /// </remarks>
    /// <param name="block">The block around a cell whose <see cref="Shape"/> has a top.</param>
    /// <param name="cornerX">0 or 1, as in <see cref="LandShape.At"/>.</param>
    /// <param name="cornerZ">0 or 1.</param>
    /// <param name="tops">Gets the four tops above the floor of the cell, by their side of the corner, x + 2z; <see cref="int.MinValue"/> for one that is not in the group.</param>
    public static LandCorner CornerOf(ReadOnlySpan<SmoothCell> block, int cornerX, int cornerZ, Span<int> tops)
    {
        block = block[..BlockCells];
        tops = tops[..4];
        int own = (1 - cornerX) | ((1 - cornerZ) << 1);
        SmoothCell cell = block[Middle], above = block[Middle + Up];
        if (!cell.IsSmooth || (cell.Height == Unit && !above.IsOpen)) // flat, see Shape
        {
            tops.Fill(None);
            tops[own] = cell.HidingHeight;
            return new LandCorner((short)cell.HidingHeight, 0, 0, (byte)(1 << own), IsWhole: false);
        }

        int count = Group(block, 0, 0, 0, cornerX, cornerZ, tops, out _, out bool ring);
        int height = Mean(block, Middle, tops, count), columns = 0;
        Span<int> all = stackalloc int[4];
        for (int i = 0; i < 4; i++)
        {
            int acrossX = tops[i ^ 1], acrossZ = tops[i ^ 2], opposite = tops[i ^ 3];
            columns |= tops[i] != None ? 1 << i : 0;
            if (tops[i] != None) all[i] = tops[i];
            else if (acrossX == None) all[i] = acrossZ != None ? acrossZ : opposite;
            else if (acrossZ == None) all[i] = acrossX;
            else all[i] = acrossX + acrossZ - opposite; // two at a diagonal are only together with a third
        }

        // The others get the same height, unless one is covered, or ends at its floor because of what is under it.
        for (int i = 0; i < 4 && ring; i++)
        {
            int layer = MathX.FloorDiv(tops[i] - 1, Unit), at = Index((i & 1) - (own & 1), layer, (i >> 1) - (own >> 1));
            if (Math.Abs(layer) == ReachY) ring = false;
            else ring = block[at + Up].IsOpen && block[at - Up].HidingHeight == Unit && (block[at - Up].IsSmooth || height > layer * Unit);
        }

        return new LandCorner((short)height, (short)(all[1] + all[3] - all[0] - all[2]), (short)(all[2] + all[3] - all[0] - all[1]), (byte)columns, ring);
    }

    private static LandShape Flat(int height, bool hasTop) => new((short)height, (short)height, (short)height, (short)height, hasTop);

    /// <summary>
    /// How high the column beside the middle one is solid at a corner of that column, above the floor of the cell in the middle.
    /// Where it is above or below this cell, the number can be nearer to the cell than the land is; the wall is only longer then, inside of
    /// the land.
    /// </summary>
    private static int Beside(ReadOnlySpan<SmoothCell> block, int x, int z, int cornerX, int cornerZ)
    {
        int at = Index(x, 0, z);
        SmoothCell here = block[at], above = block[at + Up], below = block[at - Up];
        if (here.HidingHeight == 0)
        {
            if (!below.IsSmooth || (below.Height == Unit && !here.IsOpen)) return below.HidingHeight - Unit;

            // Land that the block does not show can only take part when all of it is below the floor of this cell.
            int level = Corner(block, x, -1, z, cornerX, cornerZ, out bool unsure) - Unit;
            return level <= 0 && unsure ? -Unit : Math.Max(level, -Unit);
        }

        if (here.HidingHeight < Unit) return here.IsSmooth ? Corner(block, x, 0, z, cornerX, cornerZ) : here.Height;
        if (above.HidingHeight > 0)
        {
            if (!above.IsSmooth) return Unit + above.HidingHeight;
            if (above.Height == Unit && !block[at + Up + Up].IsOpen) return Far;

            // Here it only takes part when all of it is above this cell.
            int level = Unit + Corner(block, x, 1, z, cornerX, cornerZ, out bool unsure);
            return unsure ? Math.Min(level, Unit) : level;
        }

        return here.IsSmooth && above.IsOpen ? Corner(block, x, 0, z, cornerX, cornerZ) : Unit;
    }

    private static int Corner(ReadOnlySpan<SmoothCell> block, int x, int y, int z, int cornerX, int cornerZ) =>
        Corner(block, x, y, z, cornerX, cornerZ, out _);

    /// <summary>Height of a corner of a smooth top, above the floor of the cell that has the top. For the arguments see <see cref="Group"/>.</summary>
    private static int Corner(ReadOnlySpan<SmoothCell> block, int x, int y, int z, int cornerX, int cornerZ, out bool unsure)
    {
        Span<int> tops = stackalloc int[4];
        int count = Group(block, x, y, z, cornerX, cornerZ, tops, out unsure, out _);
        return Mean(block, Index(x, y, z), tops, count);
    }

    /// <summary>The corner of the cell at a place in the block, from the tops of its group.</summary>
    private static int Mean(ReadOnlySpan<SmoothCell> block, int at, ReadOnlySpan<int> tops, int count)
    {
        int sum = 0;
        for (int i = 0; i < 4; i++)
        {
            if (tops[i] != None) sum += tops[i] + Raise;
        }

        // Rounded with numbers above 0, so that it does not depend on the layer from which the heights are counted.
        int level = (((2 * sum) + count) / (2 * count)) - Raise;
        return level < 0 && block[at - Up] is not { IsSmooth: true, Height: Unit } ? 0 : level;
    }

    private const int Raise = 8 * Unit;

    /// <summary>
    /// Finds the tops around a corner that are one piece of land with a top there.
    /// </summary>
    /// <param name="block">The block.</param>
    /// <param name="x">Column of the cell that has the top.</param>
    /// <param name="y">Its layer, -1 to 1.</param>
    /// <param name="z">Column of the cell that has the top.</param>
    /// <param name="cornerX">Corner of this cell, 0 or 1.</param>
    /// <param name="cornerZ">Corner of this cell, 0 or 1.</param>
    /// <param name="tops">
    /// Gets the tops of the group above the floor of this cell, by the side of the corner, x + 2z. <see cref="None"/> for a column that is
    /// not in it.
    /// </param>
    /// <param name="unsure">The block ended before the answer was certain. For y = 0 it is right all the same, see <see cref="SmoothLand"/>.</param>
    /// <param name="ring">All four are joined in a ring.</param>
    /// <returns>The number of tops.</returns>
    private static int Group(ReadOnlySpan<SmoothCell> block, int x, int y, int z, int cornerX, int cornerZ, Span<int> tops, out bool unsure, out bool ring)
    {
        unsure = ring = false;
        tops = tops[..4];
        tops.Fill(None);

        // Walks around the corner in both directions. The places on the way count from this column, and SideOf gives the side of each: the way
        // from one to the next is one step on x or z.
        int side = (1 - cornerX) | ((1 - cornerZ) << 1);
        int start = side ^ (side >> 1);
        int at = Index(x, y, z);
        Walk first = new(at, y, 0, block[at].Height);
        Span<int> way = stackalloc int[(2 * Steps) + 1];
        way[Steps] = tops[side] = first.Top;

        int forward = 0, backward = 0;
        Walk here = first;
        while (forward < Steps && Step(block, here, start + forward, 1, out Walk next, ref unsure))
        {
            here = next;
            way[Steps + ++forward] = here.Top;
        }

        // All four are joined in a ring, as almost everywhere.
        if (forward == Steps && Step(block, here, start + Steps, 1, out Walk last, ref unsure) && last.At == at)
        {
            for (int i = 1; i <= Steps; i++) tops[SideOf(start + i)] = way[Steps + i];
            ring = true;
            return 4;
        }

        here = first;
        while (backward < Steps && Step(block, here, start - backward, -1, out Walk next, ref unsure))
        {
            here = next;
            way[Steps - ++backward] = here.Top;
        }

        // A row of columns, or in a spiral cave a longer one, of which each column of the corner counts once.
        ReadOnlySpan<int> row = way[(Steps - backward)..(Steps + forward + 1)];
        int count = 1;
        for (int i = 0; i < forward && !IsCut(row, backward + i); i++, count++) tops[SideOf(start + i + 1)] = row[backward + i + 1];
        for (int i = 0; i < backward && count < 4 && !IsCut(row, backward - i - 1); i++, count++) tops[SideOf(start - i - 1)] = row[backward - i - 1];
        return count;
    }

    /// <summary>The largest number of steps from a column at a corner to the others.</summary>
    private const int Steps = 3;

    /// <summary>
    /// A row of joined columns ends between a place and the next one, because two that are two steps apart differ by 1 m or more.
    /// </summary>
    private static bool IsCut(ReadOnlySpan<int> row, int place)
    {
        int a = row[place], b = row[place + 1];
        return (place > 0 && CutsLast(row[place - 1], a, b)) || (place + 2 < row.Length && CutsLast(row[place + 2], b, a));

        // Of the two steps from one to three the larger is cut, of two equal ones the lower.
        static bool CutsLast(int one, int two, int three)
        {
            if (Math.Abs(three - one) < Unit) return false;
            int step = Math.Abs(three - two), other = Math.Abs(two - one);
            return step > other || (step == other && three < one);
        }
    }

    /// <summary>The side of the corner at a place of the walk around it, x + 2z: 0, 1, 3, 2.</summary>
    private static int SideOf(int place) => (place & 3) ^ ((place & 3) >> 1);

    /// <summary>
    /// Goes from a top to the one that it is joined with in the next column, if there is one. The two differ by less than 1 m, the higher one
    /// does not float, and nothing covers the lower one. So there is never more than one, and it leads back to this one.
    /// </summary>
    private static bool Step(ReadOnlySpan<SmoothCell> block, Walk from, int place, int way, out Walk next, ref bool unsure)
    {
        next = default;
        int side = SideOf(place), change = SideOf(place + way) ^ side;
        int at = from.At + (change == 1 ? ((side & 1) == 0 ? 1 : -1) : (side & 2) == 0 ? Across : -Across);
        SmoothCell cell = block[from.At], beside = block[at];
        if (beside.IsSmooth)
        {
            bool isTop = beside.Height < Unit;
            if (!isTop)
            {
                if (from.Layer == ReachY)
                {
                    unsure = true;
                    return false;
                }

                isTop = !block[at + Up].IsSmooth;
            }

            if (isTop)
            {
                next = new Walk(at, from.Layer, from.Floor, from.Floor + beside.Height);
                return true;
            }
        }

        int step = beside.HidingHeight == Unit ? 1 : beside.IsOpen ? -1 : 0;
        if (step == 0) return false;
        if (from.Layer == step * ReachY)
        {
            unsure = true;
            return false;
        }

        // The cell above the lower one is open, the one below the higher one is full.
        if (step > 0 ? !block[from.At + Up].IsOpen : block[from.At - Up].HidingHeight < Unit) return false;
        at += step * Up;
        beside = block[at];
        if (!beside.IsSmooth || (step > 0 ? beside.Height >= cell.Height : beside.Height <= cell.Height)) return false;
        next = new Walk(at, from.Layer + step, from.Floor + (step * Unit), from.Floor + (step * Unit) + beside.Height);
        return true;
    }

    /// <summary>A top on the way around a corner: place in the block, layer, floor of its cell and height, both above the floor of the first.</summary>
    private readonly record struct Walk(int At, int Layer, int Floor, int Top);
}
