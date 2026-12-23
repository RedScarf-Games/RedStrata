using System;
using RedStrata.Core.Mathematics;
using RedStrata.Meshing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace Terraces;

/// <summary>
/// The surface of the water of one chunk on smooth land. The simulation has one level for each column; here the columns that meet at a corner
/// share a level there, and the surface goes on into the dry columns of the shore, where the slope hides it. No OpenGL is used.
/// </summary>
/// <remarks>
/// The arrays hold the columns of the chunk and one ring around it, see <see cref="Index"/>. All heights are in 1/256 m.
/// A corner is computed from the four columns around it only, so two chunks agree on the corners of their common border.
/// </remarks>
public sealed class SlopeWater
{
    /// <summary>Columns in a row of the arrays.</summary>
    public const int Row = Water.Side + 2;

    /// <summary>Columns in each array.</summary>
    public const int Columns = Row * Row;

    private const int Side = Water.Side;
    private const int Unit = SurfaceVertex.UnitsPerMetre;
    private const int Corners = (Side + 1) * (Side + 1);

    /// <summary>A side of the water that is higher is drawn as a fall.</summary>
    private const int Fall = Unit / 3;

    // A lake comes to rest with dry or barely wet columns a little below its level. It shall stay flat beside them.
    private const int Slack = Unit / 16;

    // For each corner of the chunk and each of the four columns around it, x + 2z. Null: a dry column that no water reaches there.
    private readonly CornerWater?[] _corners = new CornerWater?[Corners * 4];

    /// <summary>Height of the water at a corner. It runs out on the ground there if a lower column beside it is dry.</summary>
    private readonly record struct CornerWater(int Level, bool RunsOut);

    /// <summary>Place of a column in the arrays; -1 and 16 are the ring around the chunk.</summary>
    public static int Index(int x, int z) => ((z + 1) * Row) + x + 1;

    /// <summary>Reads the top of the land and the depth of the water that is seen for all columns of a chunk and its ring.</summary>
    public static void Read(VoxelWorld land, Water water, ChunkPos chunk, Span<int> tops, Span<int> depths)
    {
        ArgumentNullException.ThrowIfNull(land);
        ArgumentNullException.ThrowIfNull(water);
        for (int z = -1; z <= Side; z++)
        {
            for (int x = -1; x <= Side; x++)
            {
                (int wx, int wz) = ((chunk.X * Side) + x, (chunk.Z * Side) + z);
                int i = Index(x, z);
                tops[i] = land.TryGetSurface(wx, wz, out Fixed top, out _) ? top.Raw : 0;
                int depth = water.DepthAt(wx, wz);
                depths[i] = depth >= Water.Visible ? depth / (Water.Metre / Unit) : 0;

                // Thin water between deeper water is drawn too, or a stream would have holes. The ring needs the same
                // rule as the chunk, or the two chunks would not agree at their border.
                if (depth <= 0 || depth >= Water.Visible) continue;
                int wet = 0;
                if (water.DepthAt(wx - 1, wz) >= Water.Visible) wet++;
                if (water.DepthAt(wx + 1, wz) >= Water.Visible) wet++;
                if (water.DepthAt(wx, wz - 1) >= Water.Visible) wet++;
                if (water.DepthAt(wx, wz + 1) >= Water.Visible) wet++;
                if (wet >= 2) depths[i] = Unit / 64;
            }
        }
    }

    /// <summary>Replaces what is in the mesh by the water of a chunk. Positions count from the corner (0, 0) of the chunk.</summary>
    /// <param name="tops">Top of each column.</param>
    /// <param name="depths">Depth of the water that is seen on each column, 0 for a dry one.</param>
    /// <param name="ground">Corners of the ground on each column.</param>
    /// <param name="mesh">Gets the surface and the sides.</param>
    public void Build(ReadOnlySpan<int> tops, ReadOnlySpan<int> depths, ReadOnlySpan<GroundCorners> ground, SurfaceMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        mesh.Clear();
        ShareCorners(tops, depths, ground);
        for (int z = 0; z < Side; z++)
        {
            for (int x = 0; x < Side; x++)
            {
                if (depths[Index(x, z)] > 0) AddWet(x, z, tops, depths, ground, mesh);
                else AddShore(x, z, tops, ground, mesh);
            }
        }
    }

    private void ShareCorners(ReadOnlySpan<int> tops, ReadOnlySpan<int> depths, ReadOnlySpan<GroundCorners> ground)
    {
        for (int cz = 0; cz <= Side; cz++)
        {
            for (int cx = 0; cx <= Side; cx++)
            {
                (int lowest, int highest) = (int.MaxValue, int.MinValue);
                for (int k = 0; k < 4; k++)
                {
                    int i = Beside(cx, cz, k);
                    if (depths[i] > 0) (lowest, highest) = (Math.Min(lowest, tops[i] + depths[i]), Math.Max(highest, tops[i] + depths[i]));
                }

                for (int k = 0; k < 4; k++)
                {
                    _corners[(Corner(cx, cz) * 4) + k] = lowest == int.MaxValue ? null : Share(cx, cz, k, highest - lowest <= Slack, tops, depths, ground);
                }
            }
        }
    }

    /// <summary>
    /// The water at a corner as the column on side <paramref name="k"/> has it. The wet columns whose ground joins there share one level, so
    /// that over a cliff is a fall. A lake covers the cliffs in its bed: there all share it.
    /// </summary>
    private static CornerWater? Share(int cx, int cz, int k, bool calm, ReadOnlySpan<int> tops, ReadOnlySpan<int> depths, ReadOnlySpan<GroundCorners> ground)
    {
        int own = Beside(cx, cz, k), sum = 0, lowest = int.MaxValue, highest = int.MinValue;
        Span<int> bed = stackalloc int[4];
        Span<bool> with = stackalloc bool[4];
        int count = 0;
        for (int j = 0; j < 4; j++) bed[j] = GroundAt(ground[Beside(cx, cz, j)], j & 1, j >> 1);
        for (int j = 0; j < 4; j++)
        {
            int i = Beside(cx, cz, j), there = tops[i] + depths[i];
            with[j] = depths[i] > 0 && (calm || bed[j] == bed[k]);
            if (!with[j]) continue;
            (sum, count) = (sum + there, count + 1);
            (lowest, highest) = (Math.Min(lowest, there), Math.Max(highest, there));
        }

        if (count == 0) return null;
        int level = MathX.FloorDiv((2 * sum) + count, 2 * count);
        if (highest - lowest >= Unit)
        {
            if (depths[own] == 0) return null;
            level = tops[own] + depths[own];
            with.Clear();
            with[k] = true;
        }

        // A dry column at the corner is lower than the water, and no cliff lies between: the water must not stand over it. Only a column that
        // shares a side with a wet one counts. Water does not flow across a corner, so a hollow there stays dry and must not bend a lake down.
        for (int j = 0; j < 4; j++)
        {
            int i = Beside(cx, cz, j);
            if (depths[i] > 0 || level - tops[i] <= Slack) continue;
            if ((with[j ^ 1] && (level - tops[i] < Unit || bed[j] == bed[j ^ 1])) || (with[j ^ 2] && (level - tops[i] < Unit || bed[j] == bed[j ^ 2])))
            {
                return new CornerWater(level, RunsOut: true);
            }
        }

        return new CornerWater(level, RunsOut: false);
    }

    private CornerWater? CornerOf(int x, int z, int cx, int cz) => _corners[(Corner(cx, cz) * 4) + (cx - x) + (2 * (cz - z))];

    /// <summary>Height of the water of a wet column at one of its corners.</summary>
    private int WetAt(int x, int z, int cx, int cz, ReadOnlySpan<GroundCorners> ground)
    {
        CornerWater water = CornerOf(x, z, cx, cz)!.Value;
        return water.RunsOut ? Math.Min(water.Level, GroundAt(ground[Index(x, z)], cx - x, cz - z)) : water.Level;
    }

    /// <summary>The water of the neighbours reaches a dry column at this corner: no fall lies between.</summary>
    private bool Reaches(int x, int z, int cx, int cz, int top, out int level)
    {
        CornerWater? water = CornerOf(x, z, cx, cz);
        level = water?.Level ?? 0;
        return water is { RunsOut: false } && level - top < Unit;
    }

    private void AddWet(int x, int z, ReadOnlySpan<int> tops, ReadOnlySpan<int> depths, ReadOnlySpan<GroundCorners> ground, SurfaceMesh mesh)
    {
        GroundCorners own = ground[Index(x, z)];
        int h00 = WetAt(x, z, x, z, ground), h10 = WetAt(x, z, x + 1, z, ground);
        int h01 = WetAt(x, z, x, z + 1, ground), h11 = WetAt(x, z, x + 1, z + 1, ground);
        AddTop(x, z, own, h00, h10, h01, h11, mesh);

        // Each side from its corner a to its corner b, as seen from outside from left to right.
        AddSide(x, z, -1, 0, (0, 0), (0, 1), h00, h01, tops, depths, ground, mesh);
        AddSide(x, z, 1, 0, (1, 1), (1, 0), h11, h10, tops, depths, ground, mesh);
        AddSide(x, z, 0, -1, (1, 0), (0, 0), h10, h00, tops, depths, ground, mesh);
        AddSide(x, z, 0, 1, (0, 1), (1, 1), h01, h11, tops, depths, ground, mesh);
    }

    /// <summary>A dry column beside water: the surface goes on into it, and the depth test draws the shore where the slope comes out.</summary>
    private void AddShore(int x, int z, ReadOnlySpan<int> tops, ReadOnlySpan<GroundCorners> ground, SurfaceMesh mesh)
    {
        int i = Index(x, z);
        GroundCorners own = ground[i];
        Span<int> height = stackalloc int[4];
        (int sum, int count, bool seen) = (0, 0, false);
        for (int k = 0; k < 4; k++)
        {
            if (!Reaches(x, z, x + (k & 1), z + (k >> 1), tops[i], out height[k])) continue;
            (sum, count) = (sum + height[k], count + 1);
            seen |= height[k] > GroundAt(own, k & 1, k >> 1);
        }

        if (!seen) return;
        int mean = MathX.FloorDiv((2 * sum) + count, 2 * count);
        for (int k = 0; k < 4; k++)
        {
            // Without water of a neighbour there, it must not rise above the ground.
            if (!Reaches(x, z, x + (k & 1), z + (k >> 1), tops[i], out _)) height[k] = Math.Min(mean, GroundAt(own, k & 1, k >> 1));
        }

        AddTop(x, z, own, height[0], height[1], height[2], height[3], mesh);
    }

    private static void AddTop(int x, int z, in GroundCorners own, int h00, int h10, int h01, int h11, SurfaceMesh mesh)
    {
        (int x0, int z0, int x1, int z1) = (x * Unit, z * Unit, (x + 1) * Unit, (z + 1) * Unit);
        var up = new Int3(0, 1, 0);
        SurfaceVertex a = At(x0, h00, z0, up, own.H00), b = At(x0, h01, z1, up, own.H01);
        SurfaceVertex c = At(x1, h11, z1, up, own.H11), d = At(x1, h10, z0, up, own.H10);

        // Split into triangles as the ground is, so that water that lies on the ground does not cross it.
        if (Math.Abs(own.H00 - own.H11) <= Math.Abs(own.H10 - own.H01)) mesh.Quad(a, b, c, d);
        else mesh.Quad(b, c, d, a);
    }

    /// <summary>The side of a wet column where its surface lies above that of the neighbour, or above its ground if it is dry.</summary>
    private void AddSide(int x, int z, int dx, int dz, (int X, int Z) a, (int X, int Z) b, int topA, int topB,
        ReadOnlySpan<int> tops, ReadOnlySpan<int> depths, ReadOnlySpan<GroundCorners> ground, SurfaceMesh mesh)
    {
        int nx = x + dx, nz = z + dz, next = Index(nx, nz);
        GroundCorners own = ground[Index(x, z)], other = ground[next];
        int groundA = GroundAt(own, a.X, a.Z), groundB = GroundAt(own, b.X, b.Z);
        int otherA = GroundAt(other, a.X - dx, a.Z - dz), otherB = GroundAt(other, b.X - dx, b.Z - dz);
        int belowA = NextAt(nx, nz, x + a.X, z + a.Z, otherA, tops, depths, ground);
        int belowB = NextAt(nx, nz, x + b.X, z + b.Z, otherB, tops, depths, ground);
        int bottomA = Math.Min(topA, belowA), bottomB = Math.Min(topB, belowB);
        if (bottomA == topA && bottomB == topB) return;
        bool fall = Math.Max(topA - bottomA, topB - bottomB) > Fall;

        // Where the land has a wall in the same plane, the bottom leans outwards, or the two would flicker.
        bool wall = groundA > otherA || groundB > otherB;
        (int ax, int az) = wall && topA > bottomA ? Lean(x, z, dx, dz, a, ground) : default;
        (int bx, int bz) = wall && topB > bottomB ? Lean(x, z, dx, dz, b, ground) : default;
        var normal = new Int3(dx, 0, dz);
        (int x0, int z0, int x1, int z1) = ((x + a.X) * Unit, (z + a.Z) * Unit, (x + b.X) * Unit, (z + b.Z) * Unit);
        mesh.Quad(At(x0, topA, z0, normal, groundA, topA, fall), At(x0 + ax, bottomA, z0 + az, normal, groundA, topA, fall),
            At(x1 + bx, bottomB, z1 + bz, normal, groundB, topB, fall), At(x1, topB, z1, normal, groundB, topB, fall));
    }

    /// <summary>
    /// How far the bottom of a side leans outwards at a corner. If the other side of the column there is a cliff too, it leans over both, or a
    /// slit would open between the two falls.
    /// </summary>
    private static (int X, int Z) Lean(int x, int z, int dx, int dz, (int X, int Z) corner, ReadOnlySpan<GroundCorners> ground)
    {
        const int lean = Unit / 16;
        (int ox, int oz) = dx != 0 ? (0, (2 * corner.Z) - 1) : ((2 * corner.X) - 1, 0);
        bool both = GroundAt(ground[Index(x, z)], corner.X, corner.Z) > GroundAt(ground[Index(x + ox, z + oz)], corner.X - ox, corner.Z - oz);
        return both ? ((dx + ox) * lean, (dz + oz) * lean) : (dx * lean, dz * lean);
    }

    /// <summary>How high the neighbour of a side is at a corner: its water if it has some there, else its ground.</summary>
    private int NextAt(int x, int z, int cx, int cz, int groundThere, ReadOnlySpan<int> tops, ReadOnlySpan<int> depths, ReadOnlySpan<GroundCorners> ground)
    {
        int i = Index(x, z);
        if (depths[i] > 0) return WetAt(x, z, cx, cz, ground);
        return Reaches(x, z, cx, cz, tops[i], out int level) ? level : groundThere;
    }

    private static int Corner(int x, int z) => (z * (Side + 1)) + x;

    /// <summary>Place of one of the four columns around a corner.</summary>
    private static int Beside(int cx, int cz, int k) => Index(cx - (k & 1), cz - (k >> 1));

    private static int GroundAt(in GroundCorners ground, int x, int z) =>
        x == 0 ? (z == 0 ? ground.H00 : ground.H01) : z == 0 ? ground.H10 : ground.H11;

    private static SurfaceVertex At(int x, int y, int z, Int3 normal, int groundY) => At(x, y, z, normal, groundY, y, fall: false);

    /// <summary>A vertex that is as dark as the water is deep at its corner: from the surface there down to the ground.</summary>
    private static SurfaceVertex At(int x, int y, int z, Int3 normal, int groundY, int surface, bool fall)
    {
        byte deep = (byte)Math.Clamp((surface - groundY) / 2, 0, 255); // 2 m and more are dark.
        return new(x, Math.Clamp(y, short.MinValue, short.MaxValue), z, normal.X * 127, normal.Y * 127, normal.Z * 127,
            layer: 0, light: 15, secondLayer: fall ? (byte)1 : (byte)0, blend: deep);
    }
}

/// <summary>
/// The corners of the ground under the water of one chunk and its ring. To compute them reads many cells, so they are kept until the top of
/// one of these columns changes.
/// </summary>
public sealed class SlopeGround
{
    private readonly int[] _tops = new int[SlopeWater.Columns];
    private readonly GroundCorners[] _corners = new GroundCorners[SlopeWater.Columns];
    private bool _read;

    /// <summary>The corners of each column, see <see cref="SlopeWater.Index"/>.</summary>
    public ReadOnlySpan<GroundCorners> Corners => _corners;

    /// <summary>Reads the corners again if a top differs from last time.</summary>
    public void Update(VoxelWorld land, ChunkPos chunk, ReadOnlySpan<int> tops)
    {
        if (_read && tops.SequenceEqual(_tops)) return;
        tops.CopyTo(_tops);
        _read = true;
        for (int z = -1; z <= Water.Side; z++)
        {
            for (int x = -1; x <= Water.Side; x++)
            {
                int i = SlopeWater.Index(x, z);
                if (!Heights.TryGetCorners(land, (chunk.X * Water.Side) + x, (chunk.Z * Water.Side) + z, out _corners[i]))
                {
                    _corners[i] = new GroundCorners(tops[i], tops[i], tops[i], tops[i]);
                }
            }
        }
    }
}
