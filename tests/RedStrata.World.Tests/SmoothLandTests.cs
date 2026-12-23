using System;
using System.Collections.Generic;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Testing;
using RedStrata.World.Serialization;
using RedStrata.World.Voxels;

namespace RedStrata.World.Tests;

/// <summary>The shared rule for the surface of smooth land.</summary>
public static class SmoothLandTests
{
    private const MaterialFlags Ground = MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision;
    private const int Unit = SmoothLand.Unit;

    private sealed class Land
    {
        public readonly MaterialRegistry Registry = new();
        public readonly MaterialId Soil, Sand, Stone, Glass;
        public readonly BlockStateId Plank, SoilBlock;

        public Land()
        {
            Soil = Registry.RegisterMaterial("test:soil", Ground | MaterialFlags.Layered | MaterialFlags.Smooth);
            Sand = Registry.RegisterMaterial("test:sand", Ground | MaterialFlags.Layered);
            Stone = Registry.RegisterMaterial("test:stone", Ground);
            Glass = Registry.RegisterMaterial("test:glass", MaterialFlags.Solid | MaterialFlags.Collision);
            Registry.RegisterMaterial("test:water", MaterialFlags.Fluid);
            Plank = Registry.RegisterBlockState("test:plank", Stone);
            SoilBlock = Registry.RegisterBlockState("test:soil_block", Soil);
            Registry.Freeze();
        }

        public SmoothCell Cell(MaterialId material, int height = Unit) =>
            SmoothCell.Of(new CellInfo(material, default, default, 0) { Fill = (byte)height }, Registry);
    }

    /// <summary>Hills of soil. The heights come from a sum of slow and fast noise, so that some corners are cliffs.</summary>
    private sealed class Hills(Land land, double rough) : IBaseField
    {
        public GeneratorKey Key => new("test:hills", 1);

        public void SampleColumn(int x, int z, ref ColumnSample sample)
        {
            sample.Clear();
            double fast = (Hash64.Mix(Hash64.Mix(5, x), z) & 1023) / 1024.0;
            double slow = Noise.Value2(9, x / 11.0, z / 11.0) * 9;
            sample.Surface = new Fixed((int)Math.Floor((slow + (fast * rough)) * Unit));
        }

        public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample) => y < sample.Surface.CeilCell ? land.Soil : default;

        public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => default;
    }

    /// <summary>A small box of cells, open all around.</summary>
    private sealed class Box
    {
        public const int Size = 8;
        public const int Border = SmoothLand.ReachY;
        private const int Dim = Size + (2 * Border);
        private readonly SmoothCell[] _cells = new SmoothCell[Dim * Dim * Dim];
        private LandShape?[]? _shapes;

        private static int At(int x, int y, int z) => x + Border + ((y + Border) * Dim) + ((z + Border) * Dim * Dim);

        public SmoothCell this[int x, int y, int z]
        {
            get => _cells[At(x, y, z)];
            set
            {
                _cells[At(x, y, z)] = value;
                _shapes = null;
            }
        }

        /// <summary>Fills a column up to a height in 1/256 m.</summary>
        public void Column(Land land, MaterialId material, int x, int z, int top)
        {
            for (int y = 0; y < Size && y * Unit < top; y++) this[x, y, z] = land.Cell(material, Math.Min(Unit, top - (y * Unit)));
        }

        public SmoothCell[] Block(int x, int y, int z)
        {
            var block = new SmoothCell[SmoothLand.BlockCells];
            SmoothLand.Copy(_cells, At(x, y, z), Dim, Dim * Dim, block);
            return block;
        }

        public LandShape Shape(int x, int y, int z) => (_shapes ??= new LandShape?[_cells.Length])[At(x, y, z)] ??= SmoothLand.Shape(Block(x, y, z));

        /// <summary>Real height of a corner of the cell.</summary>
        public int Corner(int x, int y, int z, int cornerX, int cornerZ) => (y * Unit) + Shape(x, y, z).At(cornerX, cornerZ);
    }

    /// <summary>
    /// The rule again, straight from its description, with columns that have no end: real heights of the group of a top at a corner, by the
    /// side of the corner, null for a column that is not in it.
    /// </summary>
    private static int?[] Group(Func<int, int, int, SmoothCell> cells, int x, int y, int z, int cornerX, int cornerZ)
    {
        int[] ring = { 0, 1, 3, 2 };
        int px = x + cornerX - 1, pz = z + cornerZ - 1; // the column at the side 0
        int start = Array.IndexOf(ring, (1 - cornerX) | ((1 - cornerZ) << 1));
        var way = new List<(int Place, int Y)> { (start, y) };
        while (way.Count < 4 && Joined(way[^1], 1) is { } next) way.Add(next);
        bool closed = way.Count == 4 && Joined(way[^1], 1) is { } last && last == way[0];
        int own = 0;
        for (; !closed && own < 3 && Joined(way[0], 3) is { } before; own++) way.Insert(0, before);
        var cuts = new HashSet<int>();
        for (int i = 1; !closed && i + 1 < way.Count; i++)
        {
            int a = Height(way[i - 1]), b = Height(way[i]), c = Height(way[i + 1]);
            if (Math.Abs(a - c) < Unit) continue;
            int first = Math.Abs(a - b), second = Math.Abs(b - c);
            cuts.Add(first > second || (first == second && a < c) ? i - 1 : i);
        }

        var tops = new int?[4];
        tops[ring[start]] = Height(way[own]);
        for (int i = own; i < way.Count - 1 && !cuts.Contains(i); i++) tops[ring[way[i + 1].Place]] = Height(way[i + 1]);
        for (int i = own; i > 0 && !cuts.Contains(i - 1) && tops[ring[way[i - 1].Place]] is null; i--) tops[ring[way[i - 1].Place]] = Height(way[i - 1]);
        return tops;

        SmoothCell Cell(int place, int layer) => cells(px + (ring[place] & 1), layer, pz + (ring[place] >> 1));

        int Height((int Place, int Y) top) => (top.Y * Unit) + Cell(top.Place, top.Y).Height;

        bool IsTop(int place, int layer) => Cell(place, layer) is { IsSmooth: true } c && (c.Height < Unit || !Cell(place, layer + 1).IsSmooth);

        (int Place, int Y)? Joined((int Place, int Y) top, int step)
        {
            int place = (top.Place + step) & 3;
            foreach (int dy in new[] { 0, 1, -1 })
            {
                (int Place, int Y) other = (place, top.Y + dy);
                if (!IsTop(place, other.Y) || Math.Abs(Height(other) - Height(top)) >= Unit) continue;
                (int Place, int Y) low = dy < 0 ? other : top, high = dy < 0 ? top : other;
                if (dy == 0 || (Cell(low.Place, low.Y + 1).IsOpen && Cell(high.Place, high.Y - 1).HidingHeight == Unit)) return other;
            }

            return null;
        }
    }

    /// <summary>What <see cref="SmoothLand.CornerOf"/> has to give for a group: not alone, and the rises.</summary>
    private static (bool, int, int) Slope(int?[] tops)
    {
        int count = 0;
        foreach (int? top in tops) count += top is null ? 0 : 1;
        if (count == 1) return (false, 0, 0);
        int a = tops[0] ?? 0, b = tops[1] ?? 0, c = tops[2] ?? 0, d = tops[3] ?? 0;
        return tops switch
        {
            [null, _, _, _] when count == 3 => Rises(b + c - d, b, c, d),
            [_, null, _, _] when count == 3 => Rises(a, a + d - c, c, d),
            [_, _, null, _] when count == 3 => Rises(a, b, a + d - b, d),
            [_, _, _, null] when count == 3 => Rises(a, b, c, b + c - a),
            [not null, not null, null, null] => Rises(a, b, a, b),
            [null, null, not null, not null] => Rises(c, d, c, d),
            [not null, null, not null, null] => Rises(a, a, c, c),
            [null, not null, null, not null] => Rises(b, b, d, d),
            _ => Rises(a, b, c, d),
        };

        static (bool, int, int) Rises(int a, int b, int c, int d) => (true, b + d - a - c, c + d - a - b);
    }

    private static (bool, int, int) SlopeOf(SmoothCell[] block, int cornerX, int cornerZ)
    {
        LandCorner corner = SmoothLand.CornerOf(block, cornerX, cornerZ, new int[4]);
        Assert.Equal((int)SmoothLand.Shape(block).At(cornerX, cornerZ), (int)corner.Height);
        return (System.Numerics.BitOperations.PopCount((uint)corner.Columns) > 1, corner.RiseX, corner.RiseZ);
    }

    private static int Mean(int?[] tops)
    {
        double sum = 0;
        int count = 0;
        foreach (int? top in tops)
        {
            if (top is null) continue;
            sum += top.Value;
            count++;
        }

        return (int)Math.Floor((sum / count) + 0.5);
    }

    private static VoxelWorld World(Land land, double rough) => new(new WorldLayout(-32, 64), land.Registry, new Hills(land, rough));

    private static int Top(VoxelWorld world, int x, int z)
    {
        Assert.True(world.TryGetSurface(x, z, out Fixed top, out _));
        return top.Raw;
    }

    private static int TopCell(int top) => (top - 1) >> Fixed.Shift;

    [Test]
    public static void ACornerIsTheSameFromAllFourCells()
    {
        var land = new Land();
        VoxelWorld world = World(land, 0.9);
        int cliffs = 0, slopes = 0, negative = 0;
        var block = new SmoothCell[SmoothLand.BlockCells];
        int[] lines = { -129, -128, -127, -17, -16, -15, -1, 0, 1, 15, 16, 17, 112, 127, 128, 129 }; // chunk and region borders, and beside them
        foreach (int x in lines)
        {
            for (int z = -140; z <= 140; z++)
            {
                Check(x, z);
                Check(z, x);
            }
        }

        Assert.True(cliffs > 300 && slopes > 5000 && negative > 1000, $"{cliffs} cliffs, {slopes} slopes, {negative} below zero");

        void Check(int x, int z)
        {
            for (int i = 0; i < 4; i++)
            {
                int cx = x - (i & 1), cz = z - (i >> 1), y = TopCell(Top(world, cx, cz));
                int?[] group = Group(CellAt, cx, y, cz, i & 1, i >> 1);
                int members = 0;
                foreach (int? top in group) members += top is null ? 0 : 1;
                if (members == 4) slopes++;
                else cliffs++;
                int mean = Mean(group);
                if (mean < 0) negative++;
                LandShape shape = world.ShapeAt(new Int3(cx, y, cz));
                Assert.True(shape.HasTop);
                Assert.Equal(mean, (y * Unit) + shape.At(i & 1, i >> 1), $"corner {x}, {z} from cell {i}");
                world.CopySmoothCells(new Int3(cx, y, cz), block);
                Assert.Equal(Slope(group), SlopeOf(block, i & 1, i >> 1), $"slope {x}, {z} from cell {i}");
            }
        }

        SmoothCell CellAt(int x, int y, int z)
        {
            CellInfo info = world.Cell(new Int3(x, y, z));
            return SmoothCell.Of(in info, land.Registry);
        }
    }

    /// <summary>Columns that do not count, here lower stepped land, are filled in from the others, the same for each cell.</summary>
    [Test]
    public static void ASlopeNeedsNotAllFourColumns()
    {
        var land = new Land();
        int[] tops = { 600, 640, 700, 790 }; // by x + 2z
        for (int known = 1; known < 16; known++)
        {
            var box = new Box();
            for (int i = 0; i < 4; i++) box.Column(land, (known >> i & 1) != 0 ? land.Soil : land.Sand, 3 + (i & 1), 3 + (i >> 1), (known >> i & 1) != 0 ? tops[i] : 560);
            (int, int) expected = known switch
            {
                0b1111 => (40 + 90, 100 + 150),
                0b0111 => (80, 200),  // the fourth at 740
                0b1011 => (80, 300),
                0b1101 => (180, 200),
                0b1110 => (180, 300),
                0b0011 => (80, 0),
                0b1100 => (180, 0),
                0b0101 => (0, 200),
                0b1010 => (0, 300),
                _ => (0, 0),
            };
            for (int i = 0; i < 4; i++)
            {
                if ((known >> i & 1) == 0) continue;
                SmoothCell[] block = box.Block(3 + (i & 1), TopCell(tops[i]), 3 + (i >> 1));
                bool joins = known is not (0b0001 or 0b0010 or 0b0100 or 0b1000 or 0b1001 or 0b0110); // two at a diagonal have no common side
                Assert.Equal((joins, expected.Item1, expected.Item2), SlopeOf(block, 1 - (i & 1), 1 - (i >> 1)), $"columns {known:B4}, cell {i}");
            }
        }
    }

    /// <summary>A corner can be in the cell above that of the top, and the ground is found from close above it too.</summary>
    [Test]
    public static void TheGroundIsFoundAsFarDownAsAsked()
    {
        var land = new Land();
        VoxelWorld world = World(land, 0.9);
        int higher = 0;
        for (int i = 0; i < 20000; i++)
        {
            ulong roll = Hash64.Mix(77, i);
            int x = (int)(roll % 60) - 30, z = (int)((roll >> 8) % 60) - 30;
            var cell = new Int3(x, TopCell(Top(world, x, z)), z);
            LandShape shape = world.ShapeAt(cell);
            double highest = cell.Y + (Math.Max(Math.Max(shape.H00, shape.H10), Math.Max(shape.H01, shape.H11)) / (double)Unit);
            double above = ((roll >> 16) % 1000) / 1000.0 * 1.5, down = ((roll >> 32) % 1000) / 1000.0 * 1.5;
            bool found = world.TryGetGround(x, z, highest + above, down, out Int3 at, out LandShape same);
            if (down > above + 1e-9)
            {
                Assert.True(found && at == cell && same == shape, $"{highest + above}, {down} down, {highest} at {cell}");
                if (highest > cell.Y + 1) higher++;
            }

            // It may look on to the floor of the cell in which it ends, not further.
            if (found) Assert.True(highest + above - down < Math.Max(cell.Y + 1, highest) + 1e-9);
        }

        Assert.True(higher > 1000, higher + " above their cell");
    }

    [Test]
    public static void TheInputOfAMesherGivesWhatTheWorldGives()
    {
        const int Dim = 18;
        var land = new Land();
        VoxelWorld world = World(land, 1.6);
        for (int i = 0; i < 400; i++)
        {
            // Blocks, holes and stone near the borders of the sections that are compared.
            ulong roll = Hash64.Mix(31, i);
            int x = (int)(roll % 40) - 20, z = (int)((roll >> 8) % 40) - 20;
            int y = TopCell(Top(world, x, z)) - (int)((roll >> 16) % 3) + 1;
            if ((roll >> 24) % 3 == 0) world.SetBlock(new Int3(x, y, z), land.Plank);
            else if ((roll >> 24) % 3 == 1) world.SetSpan(new Int3(x, y - 1, z), land.Stone, default);
            else world.Excavate(new Int3(x, y - 1, z));
        }

        const int High = 16 + (2 * SmoothLand.ReachY);
        var cells = new SmoothCell[Dim * High * Dim];
        var block = new SmoothCell[SmoothLand.BlockCells];
        var other = new SmoothCell[SmoothLand.BlockCells];
        int tops = 0;
        for (int section = 0; section < 8; section++)
        {
            int ox = ((section & 1) - 1) * 16, oy = (((section >> 1) & 1) - 1) * 16, oz = ((section >> 2) - 1) * 16;
            for (int i = 0; i < cells.Length; i++)
            {
                CellInfo info = world.Cell(new Int3(ox + (i % Dim) - 1, oy + (i / Dim % High) - SmoothLand.ReachY, oz + (i / (Dim * High)) - 1));
                cells[i] = SmoothCell.Of(in info, land.Registry);
            }

            for (int i = 0; i < 4096; i++)
            {
                int x = i & 15, y = i >> 8, z = (i >> 4) & 15;
                SmoothLand.Copy(cells, x + 1 + ((y + SmoothLand.ReachY) * Dim) + ((z + 1) * Dim * High), Dim, Dim * High, block);
                world.CopySmoothCells(new Int3(ox + x, oy + y, oz + z), other);
                Assert.True(block.AsSpan().SequenceEqual(other));
                LandShape shape = SmoothLand.Shape(block);
                Assert.Equal(world.ShapeAt(new Int3(ox + x, oy + y, oz + z)), shape);
                if (shape.HasTop) tops++;
            }
        }

        Assert.True(tops > 900, tops + " tops");
    }

    /// <summary>
    /// Any mix of cells: what one column shows beside another is always covered by a wall, and no wall stands in the open. Each wall is
    /// made from the block of its own cell alone, so this holds across the border of a section as well.
    /// </summary>
    [Test]
    public static void ThereIsNoGapBetweenTwoColumns()
    {
        var land = new Land();
        int walls = 0, sloped = 0;
        var ends = new List<double>();
        for (int seed = 0; seed < 400; seed++)
        {
            Box box = Soup(land, seed);
            for (int i = 0; i < 64; i++)
            {
                int x = i & 7, z = i >> 3;
                Compare(x, z, 1, 0);
                Compare(x, z, -1, 0);
                Compare(x, z, 0, 1);
                Compare(x, z, 0, -1);
            }

            string Show(int x, int z)
            {
                var text = new System.Text.StringBuilder();
                for (int y = 0; y < Box.Size; y++) text.Append(box[x, y, z].IsSmooth ? 's' : ' ').Append(box[x, y, z].Height).Append(box[x, y, z].HidingHeight == 0 ? "- " : " ");
                return text.ToString();
            }

            // Solid parts of a column at a border, twice: at end A and at end B. And its walls towards that border.
            void Compare(int x, int z, int dx, int dz)
            {
                if ((uint)(x + dx) >= Box.Size || (uint)(z + dz) >= Box.Size) return;
                foreach (double t in new[] { 0, 0.25, 0.5, 1 })
                {
                    List<(double Low, double High)> own = Solid(box, x, z, dx, dz, t), other = Solid(box, x + dx, z + dz, -dx, -dz, t);
                    var drawn = new List<(double Low, double High)>();
                    for (int y = 0; y < Box.Size; y++)
                    {
                        SmoothCell[] block = box.Block(x, y, z);
                        if (!SmoothLand.TryGetSide(block, box.Shape(x, y, z), dx, dz, out LandSide side)) continue;
                        walls++;
                        if (side.HighA != side.HighB) sloped++;
                        drawn.Add(((y * Unit) + side.LowA + ((side.LowB - side.LowA) * t), (y * Unit) + side.HighA + ((side.HighB - side.HighA) * t)));
                    }

                    // Between any two ends nothing changes, so the middle is enough.
                    ends.Clear();
                    foreach (List<(double Low, double High)> parts in new[] { own, other, drawn })
                    {
                        foreach ((double low, double high) in parts) ends.AddRange([low, high]);
                    }

                    ends.Sort();
                    for (int i = 1; i < ends.Count; i++)
                    {
                        double at = (ends[i - 1] + ends[i]) / 2;
                        if (ends[i] - ends[i - 1] < 1e-6) continue;
                        if (Has(own, at) && !Has(other, at)) Assert.True(Has(drawn, at), $"gap: seed {seed}, column {x} {z}, side {dx} {dz}, height {at / Unit:F2}, t {t}: {Show(x, z)} against {Show(x + dx, z + dz)} own {string.Join(" ", own)} other {string.Join(" ", other)} drawn {string.Join(" ", drawn)}");
                        if (Has(drawn, at)) Assert.True(Has(own, at), $"loose wall: seed {seed}, column {x} {z}, side {dx} {dz}, height {at / Unit:F2}, t {t}: {Show(x, z)} against {Show(x + dx, z + dz)}");
                    }
                }
            }
        }

        Assert.True(walls > 10000 && sloped > 1000, $"{walls} walls, {sloped} sloped");
    }

    private static bool Has(List<(double Low, double High)> parts, double at)
    {
        foreach ((double low, double high) in parts)
        {
            if (at > low && at < high) return true;
        }

        return false;
    }

    private static List<(double Low, double High)> Solid(Box box, int x, int z, int dx, int dz, double t)
    {
        var parts = new List<(double Low, double High)>();
        for (int y = 0; y < Box.Size; y++)
        {
            // The cell under a top ends in a line, where the top begins.
            double low = box[x, y, z] is { IsSmooth: true, Height: < Unit } && box[x, y - 1, z] is { IsSmooth: true, Height: Unit } ? Edge(y - 1) - Unit : 0;
            double high = Edge(y);
            if (high > low) parts.Add(((y * Unit) + low, (y * Unit) + high));
        }

        return parts;

        double Edge(int y)
        {
            LandShape s = box.Shape(x, y, z);
            int a = dx != 0 ? s.At(dx > 0 ? 1 : 0, 0) : s.At(0, dz > 0 ? 1 : 0);
            int b = dx != 0 ? s.At(dx > 0 ? 1 : 0, 1) : s.At(1, dz > 0 ? 1 : 0);
            return a + ((b - a) * t);
        }
    }

    /// <summary>Columns of soil with other cells and holes in them. Odd seeds are mostly gentle land.</summary>
    private static Box Soup(Land land, int seed)
    {
        var box = new Box();
        for (int i = 0; i < 64; i++)
        {
            int x = i & 7, z = i >> 3;
            ulong roll = Hash64.Mix(Hash64.Mix(901, seed), i);
            int range = seed % 2 == 0 ? 6 * Unit : 5 * Unit / 4;
            box.Column(land, land.Soil, x, z, (Unit / 2 * (1 + (seed % 5))) + (int)(roll % (ulong)range));
            for (int y = 0; y < Box.Size; y++)
            {
                ulong change = Hash64.Mix(roll, y) % (seed % 2 == 0 ? 14ul : 47ul);
                if (change > 6) continue;
                SmoothCell cell = change switch
                {
                    0 or 1 => default,
                    2 or 6 => land.Cell(land.Stone), // 6 is a block
                    3 => land.Cell(land.Glass),
                    4 => land.Cell(land.Sand, 1 + (int)(roll >> 20 & 255)),
                    _ => land.Cell(land.Soil, 1 + (int)(roll >> 28 & 255)),
                };

                // Only an open top of terrain is not full.
                bool land1 = change is 2 or 4 or 5;
                if (land1 && y > 0 && box[x, y - 1, z] is { IsOpen: false } under && under.Height < Unit) box[x, y - 1, z] = land.Cell(under.IsSmooth ? land.Soil : land.Sand);
                if (land1 && !box[x, y + 1, z].IsOpen) cell = land.Cell(change == 2 ? land.Stone : change == 4 ? land.Sand : land.Soil);
                box[x, y, z] = cell;
            }
        }

        return box;
    }

    [Test]
    public static void TheShapeDoesNotDependOnTheBordersOfCells()
    {
        var land = new Land();
        for (int seed = 0; seed < 300; seed++)
        {
            Box first = Raised(0), second = Raised(1 + (seed * 37 % 700));
            int shift = 1 + (seed * 37 % 700);
            for (int i = 0; i < 4; i++)
            {
                int x = 3 + (i & 1), z = 3 + (i >> 1);
                int top = Height(x, z), moved = top + shift;
                for (int corner = 0; corner < 4; corner++)
                {
                    int a = first.Corner(x, TopCell(top), z, corner & 1, corner >> 1);
                    int b = second.Corner(x, TopCell(moved), z, corner & 1, corner >> 1);
                    Assert.Equal(a + shift, b, $"seed {seed}, cell {i}, corner {corner}");
                }
            }

            Box Raised(int by)
            {
                var box = new Box();
                for (int i = 0; i < 64; i++) box.Column(land, IsSand(i & 7, i >> 3) ? land.Sand : land.Soil, i & 7, i >> 3, Height(i & 7, i >> 3) + by);
                return box;
            }

            bool IsSand(int x, int z) => seed % 3 == 0 && (x + (z * 5)) % 7 == 0;
            int Height(int x, int z) => (2 * Unit) + (int)(Hash64.Mix(Hash64.Mix((ulong)seed, x), z) % (ulong)(seed % 2 == 0 ? 300 : 500));
        }
    }

    /// <summary>A flat field at 2.5 m, in which each test changes something at the corner (4, 4).</summary>
    private static Box Field(Land land, int top = 640)
    {
        var box = new Box();
        for (int i = 0; i < 64; i++) box.Column(land, land.Soil, i & 7, i >> 3, top);
        return box;
    }

    private static void Replace(Box box, Land land, MaterialId material, int x, int z, int top)
    {
        for (int y = 0; y < Box.Size; y++) box[x, y, z] = default;
        box.Column(land, material, x, z, top);
    }

    [Test]
    public static void AStepOfOneMetreIsACliff()
    {
        var land = new Land();
        Box box = Field(land);
        Replace(box, land, land.Soil, 4, 4, 640 + 255);
        int joined = ((4 * 640) + 255 + 2) / 4;
        Assert.Equal(joined, box.Corner(4, 3, 4, 0, 0)); // the top is in cell 3, the corner in cell 2
        Assert.Equal(joined, box.Corner(3, 2, 3, 1, 1));
        Assert.Equal(joined, box.Corner(4, 2, 4, 0, 0)); // the full cell under the top goes down with it

        Replace(box, land, land.Soil, 4, 4, 640 + 256);
        Assert.Equal(896, box.Corner(4, 3, 4, 0, 0));
        Assert.Equal(640, box.Corner(3, 2, 3, 1, 1));
        SmoothCell[] block = box.Block(4, 3, 4);
        Assert.True(SmoothLand.TryGetSide(block, SmoothLand.Shape(block), -1, 0, out LandSide side));
        Assert.Equal(new LandSide(128, 128, 0, 0), side); // the higher column draws it, each cell its part
        block = box.Block(4, 2, 4);
        Assert.True(SmoothLand.TryGetSide(block, SmoothLand.Shape(block), -1, 0, out side));
        Assert.Equal(new LandSide(256, 256, 128, 128), side);
        block = box.Block(3, 2, 4);
        Assert.False(SmoothLand.TryGetSide(block, SmoothLand.Shape(block), 1, 0, out _));
    }

    [Test]
    public static void OtherColumnsDoNotCount()
    {
        var land = new Land();
        Box box = Field(land);
        Replace(box, land, land.Soil, 3, 3, 700);
        int joined = (700 + 640 + 640 + 1) / 3;
        foreach ((MaterialId material, int top) in new[]
        {
            (land.Stone, 768), (land.Stone, 1800), (land.Sand, 600), (land.Sand, 700 - 255), (land.Glass, 1024), (land.Sand, 300), (land.Stone, 256), (land.Stone, 0),
        })
        {
            Replace(box, land, material, 4, 4, top);
            Assert.Equal(joined, box.Corner(3, 2, 3, 1, 1), "beside " + top);
            Assert.Equal(joined, box.Corner(4, 2, 3, 0, 1), "beside " + top);
        }

        // Without a common side the two are not joined.
        Replace(box, land, land.Stone, 4, 3, 1024);
        Replace(box, land, land.Stone, 3, 4, 1024);
        Replace(box, land, land.Soil, 4, 4, 660);
        Assert.Equal(700, box.Corner(3, 2, 3, 1, 1));
        Assert.Equal(660, box.Corner(4, 2, 4, 0, 0));
    }

    /// <summary>A hill that rises by less than 1 m from cell to cell is one surface, also where the diagonal rises by more.</summary>
    [Test]
    public static void ASteepHillIsSmooth()
    {
        var land = new Land();
        var box = new Box();
        for (int i = 0; i < 64; i++) box.Column(land, land.Soil, i & 7, i >> 3, 100 + (((i & 7) + (i >> 3)) * 130));
        for (int i = 0; i < 36; i++)
        {
            int x = 1 + (i % 6), z = 1 + (i / 6), top = 100 + ((x + z) * 130);
            LandShape shape = box.Shape(x, TopCell(top), z);
            int floor = TopCell(top) * Unit;
            Assert.Equal((top - 130, top, top, top + 130), (floor + shape.H00, floor + shape.H10, floor + shape.H01, floor + shape.H11));
        }

        // The most that four sides allow.
        box = new Box();
        foreach ((int x, int z, int top) in new[] { (3, 3, 257), (4, 3, 512), (3, 4, 512), (4, 4, 767) }) box.Column(land, land.Soil, x, z, top);
        foreach ((int x, int z) in new[] { (3, 3), (4, 3), (3, 4), (4, 4) }) Assert.Equal(512, box.Corner(x, x + z == 8 ? 2 : 1, z, 4 - x, 4 - z));
    }

    [Test]
    public static void TheRimOfAPitIsSmooth()
    {
        var land = new Land();
        Box box = Field(land, 700);
        for (int i = 0; i < 9; i++) Replace(box, land, land.Soil, 3 + (i % 3), 3 + (i / 3), 200);
        Replace(box, land, land.Soil, 2, 4, 760);
        Assert.Equal(730, box.Corner(2, 2, 4, 1, 0));
        Assert.Equal(730, box.Corner(2, 2, 3, 1, 1));
        Assert.Equal(200, box.Corner(3, 0, 4, 0, 0));
        Assert.Equal(700, box.Corner(2, 2, 2, 1, 1)); // three of the rim at the corner of the pit
        Assert.Equal(200, box.Corner(3, 0, 3, 0, 0));

        SmoothCell[] block = box.Block(2, 2, 4);
        Assert.True(SmoothLand.TryGetSide(block, SmoothLand.Shape(block), 1, 0, out LandSide side));
        Assert.Equal(new LandSide(730 - 512, 730 - 512, 0, 0), side);
        Assert.Equal((true, 0, 120), SlopeOf(block, 1, 0)); // along the rim
    }

    /// <summary>A way around a corner with a cliff at one side falls apart where two columns that are two steps apart differ by 1 m.</summary>
    [Test]
    public static void ARowOfColumnsIsCutAtItsLargerStep()
    {
        var land = new Land();
        // Heights on the way around the corner; the last and the first are the cliff. And the corner for each.
        Check([490, 700, 750, 800], [490, 750, 750, 750]);
        Check([500, 550, 760, 800], [525, 525, 780, 780]);
        Check([500, 755, 755, 1010], [755, 755, 755, 755]);
        Check([500, 628, 756, 884], [500, 628, 820, 820]);
        Check([884, 756, 628, 500], [820, 820, 628, 500]);
        Check([500, 700, 900, 1100], [500, 700, 1000, 1000]);

        void Check(int[] tops, int[] corners)
        {
            int[] ring = { 0, 1, 3, 2 };
            var box = new Box();
            for (int i = 0; i < 4; i++) box.Column(land, land.Soil, 3 + (ring[i] & 1), 3 + (ring[i] >> 1), tops[i]);
            for (int i = 0; i < 4; i++)
            {
                int side = ring[i], x = 3 + (side & 1), z = 3 + (side >> 1);
                Assert.Equal(corners[i], box.Corner(x, TopCell(tops[i]), z, 1 - (side & 1), 1 - (side >> 1)), $"{string.Join(" ", tops)}: {i}");
            }
        }
    }

    /// <summary>Two cells up and down are enough: any mix of cells has the corners that columns without an end give.</summary>
    [Test]
    public static void TheBlockShowsAllThatCounts()
    {
        var land = new Land();
        int corners = 0, joined = 0, whole = 0;
        for (int seed = 0; seed < 600; seed++)
        {
            Box box = Soup(land, seed);
            for (int i = 0; i < 36 * Box.Size; i++)
            {
                int x = 1 + (i % 6), z = 1 + (i / 6 % 6), y = i / 36;
                SmoothCell cell = box[x, y, z];
                if (!cell.IsSmooth || (cell.Height == Unit && !box[x, y + 1, z].IsOpen)) continue;
                for (int corner = 0; corner < 4; corner++)
                {
                    int?[] group = Group(CellAt, x, y, z, corner & 1, corner >> 1);
                    int expected = Mean(group);
                    if (box[x, y - 1, z] is not { IsSmooth: true, Height: Unit }) expected = Math.Max(expected, y * Unit);
                    Assert.Equal(expected, box.Corner(x, y, z, corner & 1, corner >> 1), $"seed {seed}, cell {x} {y} {z}, corner {corner}");
                    Assert.True(Math.Abs(Mean(group) - (y * Unit) - cell.Height) < Unit);
                    Assert.Equal(Slope(group), SlopeOf(box.Block(x, y, z), corner & 1, corner >> 1), $"seed {seed}, cell {x} {y} {z}, corner {corner}: {string.Join(" ", group)}");
                    corners++;
                    var tops = new int[4];
                    LandCorner land1 = SmoothLand.CornerOf(box.Block(x, y, z), corner & 1, corner >> 1, tops);
                    for (int side = 0; side < 4; side++)
                    {
                        Assert.Equal(group[side] - (y * Unit) ?? int.MinValue, tops[side]);
                        Assert.Equal(group[side] is not null, (land1.Columns >> side & 1) != 0);
                        if (!land1.IsWhole) continue;
                        int cx = x + (corner & 1) - 1 + (side & 1), cz = z + (corner >> 1) - 1 + (side >> 1);
                        Assert.Equal(expected, box.Corner(cx, TopCell(group[side]!.Value), cz, 1 - (side & 1), 1 - (side >> 1)));
                        whole++;
                    }
                    if (expected != (y * Unit) + cell.Height) joined++;
                }
            }

            SmoothCell CellAt(int x, int y, int z) => y < -Box.Border || y >= Box.Size + Box.Border ? default : box[x, y, z];
        }

        Assert.True(corners > 50000 && joined > 20000 && whole > 10000, $"{corners} corners, {joined} joined, {whole} whole");
    }

    [Test]
    public static void ABlockOnFullLandKeepsItFlat()
    {
        var land = new Land();
        Box box = Field(land, 600);
        Replace(box, land, land.Soil, 4, 4, 768);
        Assert.True(box.Corner(4, 2, 4, 0, 0) < 768);
        box[4, 3, 4] = land.Cell(land.Stone);
        LandShape shape = box.Shape(4, 2, 4);
        Assert.True(shape.IsFlat && shape.H00 == Unit && !shape.HasTop);
        Assert.Equal((768 + (3 * 600) + 2) / 4, box.Corner(3, 2, 3, 1, 1)); // the neighbours still run up to it
        box[4, 3, 4] = land.Cell(land.Glass);
        Assert.True(box.Shape(4, 2, 4) is { IsFlat: true, HasTop: true });

        // The land under a block that floats over it has its normal shape.
        Replace(box, land, land.Soil, 4, 4, 700);
        LandShape open = box.Shape(4, 2, 4);
        box[4, 3, 4] = land.Cell(land.Stone);
        Assert.Equal(open, box.Shape(4, 2, 4));
        Assert.Equal((700 + (3 * 600) + 2) / 4 - 512, (int)open.H00);
    }

    [Test]
    public static void TheRoofOfATunnelStaysApartFromTheLandBelow()
    {
        var land = new Land();
        Box box = Field(land); // 2.5 m
        for (int z = 0; z < Box.Size; z++)
        {
            for (int x = 4; x < Box.Size; x++)
            {
                Replace(box, land, land.Soil, x, z, 900);
                box[x, 2, z] = default; // a floor at 2 m, a roof from 3 m to 3.52 m
            }
        }

        Assert.Equal((640 + 512) / 2, box.Corner(3, 2, 4, 1, 0)); // joins with the floor
        Assert.Equal((640 + 512) / 2, box.Corner(4, 1, 4, 0, 0));
        Assert.Equal(900, box.Corner(4, 3, 4, 0, 0));
        Assert.Equal(900, box.Corner(5, 3, 4, 0, 0));
    }

    [Test]
    public static void ACornerDoesNotSinkIntoStone()
    {
        var land = new Land();
        Box box = Field(land, 600);
        Replace(box, land, land.Soil, 4, 4, 800); // 3.1 m; the corner is at 2.5 m
        Assert.Equal(650, box.Corner(4, 3, 4, 0, 0));
        box[4, 2, 4] = land.Cell(land.Stone);
        Assert.Equal(768, box.Corner(4, 3, 4, 0, 0));
        Assert.Equal(650, box.Corner(3, 2, 3, 1, 1));
    }

    [Test]
    public static void TheEdgeOfTheLandIsACliffAndABlockOfSoilIsNoLand()
    {
        var land = new Land();
        Box box = Field(land);
        Assert.True(box.Shape(0, 2, 3) is { H00: 128, H01: 128 });
        VoxelWorld world = World(land, 0);
        var cell = new Int3(2, 30, 2);
        world.SetBlock(cell, land.SoilBlock);
        LandShape shape = world.ShapeAt(cell);
        Assert.True(shape is { IsFlat: true, H00: Unit, HasTop: true });
        CellInfo info = world.Cell(cell);
        Assert.False(SmoothCell.Of(in info, land.Registry).IsSmooth);
    }

    [Test]
    public static void TheTrianglesMeetTheCorners()
    {
        var shape = new LandShape(0, 100, 40, 90, true); // 90 against 60
        Assert.False(shape.SplitsFromLowCorner);
        Assert.True(new LandShape(0, 100, 40, 60, true).SplitsFromLowCorner);
        Assert.True(new LandShape(0, 60, 0, 60, true).SplitsFromLowCorner);
        foreach (LandShape s in new[] { shape, new LandShape(0, 100, 40, 60, true), new LandShape(-200, 30, 500, 7, true) })
        {
            for (int corner = 0; corner < 4; corner++) Assert.Equal((double)s.At(corner & 1, corner >> 1), s.HeightAt(corner & 1, corner >> 1));
            Assert.Equal((s.H00 + s.H10) / 2.0, s.HeightAt(0.5, 0));
            Assert.Equal((s.H01 + s.H11) / 2.0, s.HeightAt(0.5, 1));
            Assert.Equal((s.H00 + s.H01) / 2.0, s.HeightAt(0, 0.5));
            Assert.Equal((s.H10 + s.H11) / 2.0, s.HeightAt(1, 0.5));
            Assert.Equal((s.SplitsFromLowCorner ? s.H00 + s.H11 : s.H10 + s.H01) / 2.0, s.HeightAt(0.5, 0.5));
        }
    }

    [Test]
    public static void SmoothNeedsLayeredAndIsNotStored()
    {
        var registry = new MaterialRegistry();
        Assert.Throws<ArgumentException>(() => registry.RegisterMaterial("a", Ground | MaterialFlags.Smooth));
        Assert.False(registry.HasSmooth);
        Assert.Equal(1, registry.MaterialCount);

        byte[] stepped = Palette(Ground | MaterialFlags.Layered, out _);
        byte[] smooth = Palette(Ground | MaterialFlags.Layered | MaterialFlags.Smooth, out MaterialRegistry game);
        Assert.True(stepped.AsSpan().SequenceEqual(smooth));
        var r = new ByteReader(stepped);
        WorldPalette stored = WorldPalette.Read(ref r);
        Assert.False(stored.Bind(game, out MaterialRegistry bound, out _));
        Assert.True(bound.HasSmooth);

        static byte[] Palette(MaterialFlags flags, out MaterialRegistry game)
        {
            game = new MaterialRegistry();
            MaterialId id = game.RegisterMaterial("soil", flags);
            Assert.Equal((flags & MaterialFlags.Smooth) != 0, game.IsSmooth(id));
            game.Freeze();
            var palette = new WorldPalette();
            palette.Bind(game, out _, out _);
            using var w = new ByteWriter();
            palette.Write(w);
            return w.ToArray();
        }
    }
}
