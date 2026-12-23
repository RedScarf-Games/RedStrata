using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Meshing.Tests;

/// <summary>Smooth land in <see cref="SteppedMesher"/>: the picture has the shape of <see cref="SmoothLand"/> and no holes.</summary>
public static class SlopeTests
{
    private const int Size = SectionMesher.SectionSize;
    private const int Unit = SurfaceVertex.UnitsPerMetre;
    private const ushort SoilLayer = 20, SoilSide = 21;
    private static readonly WorldLayout Layout = new(-32, 48);

    [Test]
    public static void NoRayComesThroughTheLand()
    {
        for (int seed = 0; seed < 12; seed++)
        {
            var land = new Land(seed);
            var scene = new Scene(land, new Int3(-2, -1, -2), new Int3(3, 3, 3), overlap: 0);
            scene.CheckRays(40_000, seed);
        }
    }

    [Test]
    public static void LandOfNothingButCliffsIsClosed()
    {
        // Each column is at least 1 m higher or lower than the four beside it.
        for (int seed = 0; seed < 4; seed++)
        {
            int s = seed;
            Land land = null!;
            land = new Land(seed)
            {
                Cells = at =>
                {
                    int top = (((at.X + at.Z) & 1) == 0 ? 0 : 9 * Unit) + (Noise(at.X, 0, at.Z, s) % (8 * Unit)) - (at.Y * Unit);
                    return top <= 0 ? default : land.Soil(Math.Min(Unit, top));
                },
            };
            var scene = new Scene(land, new Int3(-2, -1, -2), new Int3(3, 3, 3), overlap: 0);
            scene.CheckRays(40_000, seed);
        }
    }

    [Test]
    public static void TheLargestMeshIsClosed()
    {
        // Every cell has a top, a bottom and other land beside it: high smooth cells between low stepped ones, in all layers.
        Land land = null!;
        land = new Land(0)
        {
            Cells = at => at.Y < Layout.MinY || at.Y >= Layout.MaxY ? default
                : ((at.X + at.Y + at.Z) & 1) == 0 ? land.Soil(200 + (Noise(at.X, at.Y, at.Z, 1) % 56)) : land.Sand(1 + (Noise(at.X, at.Y, at.Z, 2) % 40)),
        };
        int largest = 0;
        Scene.ForEachSection(land, new Int3(-1, 0, -1), new Int3(2, 2, 2), 1, null, (_, mesh) =>
        {
            largest = Math.Max(largest, mesh.Surface.VertexCount / 4);
            foreach (SurfaceVertex v in mesh.Surface.Vertices)
            {
                Assert.True(v.X is >= -1 and <= (Size * Unit) + 1 && v.Z is >= -1 and <= (Size * Unit) + 1 && v.Y is >= -258 and <= (Size * Unit) + 256, $"{v.X}, {v.Y}, {v.Z}");
            }
        });

        // Quads: ten for a cell with four walls and six for one without, strips at the edges included. The renderer's indices have 32 bits.
        Assert.Equal(Size * Size * Size * 8, largest);
        var scene = new Scene(land, new Int3(-1, 0, -1), new Int3(2, 2, 2), overlap: 0);
        scene.CheckRaysOverLowCells(40_000, 40);
    }

    [Test]
    public static void TopsHaveTheHeightOfTheRule()
    {
        Span<SmoothCell> block = stackalloc SmoothCell[SmoothLand.BlockCells];
        int slopes = 0;
        for (int seed = 0; seed < 12; seed++)
        {
            var land = new Land(seed);
            var scene = new Scene(land, new Int3(-1, -1, -1), new Int3(3, 3, 3), overlap: 0);
            Dictionary<Int3, List<Triangle>> tops = scene.Tops();
            for (int z = -Size; z < 2 * Size; z++)
            {
                for (int y = -Size; y < 2 * Size; y++)
                {
                    for (int x = -Size; x < 2 * Size; x++)
                    {
                        var at = new Int3(x, y, z);
                        land.Block(at, block);
                        LandShape shape = SmoothLand.Shape(block);
                        bool visible = shape.HasTop && land.Looks(land.Cell(at)).Mode == VoxelRenderMode.Surface;
                        if (!visible)
                        {
                            Assert.False(tops.ContainsKey(at), $"seed {seed}: a top at {at}");
                            continue;
                        }

                        Assert.True(tops.Remove(at, out List<Triangle>? triangles), $"seed {seed}: no top at {at}, {shape}");
                        slopes += shape.IsFlat ? 0 : 1;
                        for (int i = 0; i < 9; i++)
                        {
                            double u = ((i % 3) + 0.3) / 3, v = ((i / 3) + 0.2) / 3;
                            Assert.Near(y + (shape.HeightAt(u, v) / Unit), HeightOf(triangles!, x + u, z + v), 1e-9, $"seed {seed}: {at} {shape}");
                        }
                    }
                }
            }
        }

        Assert.True(slopes > 5000, $"{slopes} slopes");
    }

    [Test]
    public static void ACornerLooksTheSameInAllCells()
    {
        // Hills without blocks, caves and cliffs, so all four cells at a corner share it, also over the borders of sections.
        int shared = 0, tilted = 0;
        for (int seed = 0; seed < 6; seed++)
        {
            var land = new Land(seed, hillsOnly: true);
            var seen = new Dictionary<(int X, int Y, int Z), SurfaceVertex>();
            Scene.ForEachSection(land, new Int3(-1, -1, -1), new Int3(2, 3, 2), 0, new Shade(), (section, mesh) =>
            {
                foreach (SurfaceVertex v in mesh.Surface.Vertices)
                {
                    if (v.NormalY <= 0)
                    {
                        continue;
                    }

                    var at = (v.X + (section.X * Size * Unit), v.Y + (section.Y * Size * Unit), v.Z + (section.Z * Size * Unit));
                    if (!seen.TryAdd(at, v))
                    {
                        SurfaceVertex w = seen[at];
                        shared++;
                        tilted += v.NormalY < 127 ? 1 : 0;
                        Assert.Equal((w.NormalX, w.NormalY, w.NormalZ, w.Light, w.Occlusion), (v.NormalX, v.NormalY, v.NormalZ, v.Light, v.Occlusion), $"seed {seed}: {at}");
                        double length = Math.Sqrt((v.NormalX * v.NormalX) + (v.NormalY * v.NormalY) + (v.NormalZ * v.NormalZ));
                        Assert.Near(127, length, 1.5);
                    }
                }
            });
        }

        Assert.True(shared > 10_000 && tilted > shared / 2, $"{shared} shared, {tilted} tilted");
    }

    [Test]
    public static void JoinedCornersHaveNoLightSeamBesideBlocksAndCaves()
    {
        // The same height and the same normal: cells that join. Their corner is lit alike whatever stands around it.
        int shared = 0, shaded = 0;
        for (int seed = 0; seed < 8; seed++)
        {
            var seen = new Dictionary<(int X, int Y, int Z, int NormalX, int NormalZ), SurfaceVertex>();
            Scene.ForEachSection(new Land(seed), new Int3(-1, -1, -1), new Int3(2, 3, 2), 0, new Shade(), (section, mesh) =>
            {
                foreach (SurfaceVertex v in mesh.Surface.Vertices)
                {
                    if (v.Layer != SoilLayer || v.NormalY == 127)
                    {
                        continue;
                    }

                    var at = (v.X + (section.X * Size * Unit), v.Y + (section.Y * Size * Unit), v.Z + (section.Z * Size * Unit), v.NormalX, v.NormalZ);
                    if (!seen.TryAdd(at, v))
                    {
                        shared++;
                        shaded += v.Occlusion < SurfaceVertex.Open ? 1 : 0;
                        Assert.Equal((seen[at].Light, seen[at].Occlusion), (v.Light, v.Occlusion), $"seed {seed}: {at}");
                    }
                }
            });
        }

        Assert.True(shared > 3000 && shaded > 100, $"{shared} shared, {shaded} shaded");
    }

    [Test]
    public static void CellsOfOnePieceOfLandLookTheSameAtTheirCorner()
    {
        // Steep land falls apart into pieces with walls between them. All cells that share a corner see the same group of columns there.
        Span<SmoothCell> block = stackalloc SmoothCell[SmoothLand.BlockCells];
        Span<int> tops = stackalloc int[4];
        int pairs = 0, partial = 0;
        for (int seed = 0; seed < 6; seed++)
        {
            var land = new Land(seed, hillsOnly: true, steep: true);
            var seen = new Dictionary<(Int3 Cell, int Corner), SurfaceVertex>();
            Scene.ForEachSection(land, new Int3(-1, -1, -1), new Int3(2, 4, 2), 0, new Shade(), (section, mesh) =>
            {
                ReadOnlySpan<SurfaceVertex> vertices = mesh.Surface.Vertices;
                for (int i = 0; i < vertices.Length; i += 4)
                {
                    double x = 0, z = 0;
                    foreach (SurfaceVertex v in vertices.Slice(i, 4))
                    {
                        (x, z) = (x + v.X, z + v.Z);
                    }

                    if (vertices[i].NormalY <= 0 || vertices[i].Layer != SoilLayer)
                    {
                        continue;
                    }

                    (int cellX, int cellZ) = ((int)(x / 4) / Unit, (int)(z / 4) / Unit);
                    foreach (SurfaceVertex v in vertices.Slice(i, 4))
                    {
                        // By the column and the corner. In these heights a column has one top.
                        int corner = (v.X / Unit) - cellX + (2 * ((v.Z / Unit) - cellZ));
                        if (corner is >= 0 and < 4 && v.X % Unit == 0 && v.Z % Unit == 0)
                        {
                            seen[(new Int3(cellX + (section.X * Size), v.Y + (section.Y * Size * Unit), cellZ + (section.Z * Size)), corner)] = v;
                        }
                    }
                }
            });

            for (int i = 0; i < 4 * Size * Size * 4 * Size; i++)
            {
                var at = new Int3((i % (2 * Size)) - Size, (i / (4 * Size * Size)) - Size, (i / (2 * Size) % (2 * Size)) - Size);
                land.Block(at, block);
                LandShape shape = SmoothLand.Shape(block);
                if (!shape.HasTop || !block[SmoothLand.Index(0, 0, 0)].IsSmooth)
                {
                    continue;
                }

                for (int corner = 0; corner < 4; corner++)
                {
                    int height = (at.Y * Unit) + shape.At(corner & 1, corner >> 1), own = 3 ^ corner;
                    if (!seen.TryGetValue((new Int3(at.X, height, at.Z), corner), out SurfaceVertex v))
                    {
                        continue; // flat, one quad with others
                    }

                    int columns = SmoothLand.CornerOf(block, corner & 1, corner >> 1, tops).Columns;
                    for (int side = 0; side < 4; side++)
                    {
                        var other = new Int3(at.X + (side & 1) - (own & 1), height, at.Z + (side >> 1) - (own >> 1));
                        if (side != own && (columns >> side & 1) != 0 && seen.TryGetValue((other, 3 ^ side), out SurfaceVertex w))
                        {
                            pairs++;
                            partial += columns != 15 ? 1 : 0;
                            Assert.Equal((w.NormalX, w.NormalY, w.NormalZ, w.Light, w.Occlusion), (v.NormalX, v.NormalY, v.NormalZ, v.Light, v.Occlusion), $"seed {seed}: {at}, corner {corner}, columns {columns}");
                        }
                    }
                }
            }
        }

        Assert.True(pairs > 20_000 && partial > 5000, $"{pairs} pairs, {partial} of them with less than four columns");
    }

    [Test]
    public static void WallsOfSlopesAreShadedWithoutSteps()
    {
        int shared = 0, shaded = 0;
        for (int seed = 0; seed < 6; seed++)
        {
            var seen = new Dictionary<(int X, int Y, int Z, int NormalX, int NormalZ), SurfaceVertex>();
            Scene.ForEachSection(new Land(seed, hillsOnly: true, steep: true), new Int3(-1, -1, -1), new Int3(2, 4, 2), 0, null, (section, mesh) =>
            {
                foreach (SurfaceVertex v in mesh.Surface.Vertices)
                {
                    var at = (v.X + (section.X * Size * Unit), v.Y + (section.Y * Size * Unit), v.Z + (section.Z * Size * Unit), v.NormalX, v.NormalZ);
                    if (v.NormalY == 0 && !seen.TryAdd(at, v))
                    {
                        shared++;
                        shaded += v.Occlusion < SurfaceVertex.Open ? 1 : 0;
                        Assert.Equal(seen[at].Occlusion, v.Occlusion, $"seed {seed}: {at}");
                    }
                }
            });
        }

        Assert.True(shared > 1000 && shaded > 500, $"{shared} shared, {shaded} shaded");
    }

    [Test]
    public static void FlatSmoothLandIsDrawnAsSteppedLand()
    {
        var bytes = new List<byte[]>();
        foreach (bool smooth in (ReadOnlySpan<bool>)[true, false])
        {
            foreach (int height in (ReadOnlySpan<int>)[(4 * Unit) + 100, 5 * Unit])
            {
                var materials = new MaterialRegistry();
                MaterialId soil = materials.RegisterMaterial("test:soil",
                    MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Layered | (smooth ? MaterialFlags.Smooth : MaterialFlags.None));
                materials.RegisterMaterial("test:other", MaterialFlags.Solid | MaterialFlags.Layered | MaterialFlags.Smooth);
                materials.Freeze();
                var world = new FakeWorld((x, y, z) =>
                    y * Unit >= height ? default : new CellInfo(soil, default, default, 0) { Fill = (byte)Math.Min(Unit, height - (y * Unit)) });
                var mesher = new SectionMesher(world, Layout, (in CellInfo c) => c.Material.IsAir ? VoxelAppearance.Invisible : new VoxelAppearance(VoxelRenderMode.Surface, 1, 2, 3), null, materials);
                var input = new SectionInput();
                mesher.Gather(0, 0, 0, input);
                Assert.Equal(smooth, input.HasSmooth);
                var mesh = new SurfaceMesh();
                new SteppedMesher().Build(new SurfaceInput(input), mesh);
                Assert.Equal(4, mesh.VertexCount);
                bytes.Add(mesh.Bytes.ToArray());
            }
        }

        Assert.SequenceEqual(bytes[2], bytes[0]);
        Assert.SequenceEqual(bytes[3], bytes[1]);
    }

    [Test]
    public static void AWallIsDrawnBesideFloatingLandOfTheSamePiece()
    {
        // The cell at 6, 5, 5 has nothing below it. At its corners it ends at its floor, and the land beside it goes on further down.
        var materials = new MaterialRegistry();
        MaterialId soil = materials.RegisterMaterial("test:soil", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Layered | MaterialFlags.Smooth);
        materials.Freeze();
        var world = new FakeWorld((x, y, z) =>
        {
            int height = (5 * Unit) + (z < 5 ? 200 : z == 5 || x >= 6 ? 10 : -200) - (y * Unit);
            return height <= 0 || (x, y, z) == (6, 4, 5) ? default : new CellInfo(soil, default, default, 0) { Fill = (byte)Math.Min(Unit, height) };
        });
        var mesher = new SectionMesher(world, Layout, (in CellInfo c) => c.Material.IsAir ? VoxelAppearance.Invisible : new VoxelAppearance(VoxelRenderMode.Surface, 1, 2, 3), null, materials);
        var input = new SectionInput();
        mesher.Gather(0, 0, 0, input);
        var mesh = new SurfaceMesh();
        new SteppedMesher { Overlap = 0 }.Build(new SurfaceInput(input), mesh);
        bool found = false;
        for (int i = 0; i < mesh.VertexCount; i += 4)
        {
            // From the cell 5, 4, 5 to the hole beside it, up to the edge of the land.
            ReadOnlySpan<SurfaceVertex> quad = mesh.Vertices.Slice(i, 4);
            bool atHole = true;
            int highest = 0;
            foreach (SurfaceVertex v in quad)
            {
                atHole &= v.NormalX == 127 && v.X == 6 * Unit && v.Z is >= 5 * Unit and <= 6 * Unit && v.Y is >= 4 * Unit and <= 5 * Unit;
                highest = Math.Max(highest, v.Y);
            }

            found |= atHole && highest > (4 * Unit) + 200;
        }

        Assert.True(found);
    }

    [Test]
    public static void SlopesAllocateNothing()
    {
        var land = new Land(1);
        var input = new SectionInput();
        new SectionMesher(land, Layout, land.Looks, null, land.Materials).Gather(0, 0, 0, input);
        var mesher = new SteppedMesher();
        var mesh = new SurfaceMesh();
        mesher.Build(new SurfaceInput(input), mesh);
        mesh.Clear();
        long before = GC.GetAllocatedBytesForCurrentThread();
        mesher.Build(new SurfaceInput(input), mesh);
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private sealed class Shade : IVoxelLightQuery
    {
        public byte LightAt(Int3 cell) => (byte)Noise(cell.X, cell.Y, cell.Z, 77);
    }

    private static double HeightOf(List<Triangle> triangles, double x, double z)
    {
        double found = double.NaN;
        foreach (Triangle t in triangles)
        {
            if (t.Hit(new Double3(x, 100, z), new Double3(0, -1, 0), out double at, out _))
            {
                Assert.True(double.IsNaN(found) || Math.Abs(found - (100 - at)) < 1e-9, $"two tops at {x}, {z}");
                found = 100 - at;
            }
        }

        return found;
    }

    /// <summary>Hills and cliffs of soil with caves, rock, glass and stepped sand in and on them.</summary>
    internal sealed class Land : IVoxelQuery
    {
        private readonly int _seed;
        private readonly bool _hillsOnly, _steep;
        private readonly MaterialId _soil, _sand, _stone, _glass;
        private readonly BlockStateId _soilBlock;

        public readonly MaterialRegistry Materials = new();

        /// <summary>Other land than hills.</summary>
        public Func<Int3, CellInfo>? Cells { get; init; }

        public CellInfo Soil(int height) => new(_soil, default, default, 0) { Fill = (byte)height };

        public CellInfo Sand(int height) => new(_sand, default, default, 0) { Fill = (byte)height };

        public Land(int seed, bool hillsOnly = false, bool steep = false)
        {
            (_seed, _hillsOnly, _steep) = (seed, hillsOnly, steep);
            const MaterialFlags ground = MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision;
            _soil = Materials.RegisterMaterial("test:soil", ground | MaterialFlags.Layered | MaterialFlags.Smooth);
            _sand = Materials.RegisterMaterial("test:sand", ground | MaterialFlags.Layered);
            _stone = Materials.RegisterMaterial("test:stone", ground);
            _glass = Materials.RegisterMaterial("test:glass", MaterialFlags.Solid | MaterialFlags.Collision);
            _soilBlock = Materials.RegisterBlockState("test:soil_block", _soil);
            Materials.Freeze();
        }

        public VoxelAppearance Looks(in CellInfo cell) =>
            cell.Material == _soil && cell.Block.IsNone ? new VoxelAppearance(VoxelRenderMode.Surface, SoilLayer, SoilSide, 22)
            : cell.Material == _sand || (cell.Material == _soil && _seed % 2 == 1) ? new VoxelAppearance(VoxelRenderMode.Surface, 10, 11, 12)
            : cell.Material == _glass ? new VoxelAppearance(VoxelRenderMode.Translucent, 4, 4, 4)
            : cell.Material.IsAir ? VoxelAppearance.Invisible : new VoxelAppearance(VoxelRenderMode.Opaque, 1, 2, 3);

        public CellInfo Cell(Int3 cell)
        {
            if (Cells is not null)
            {
                return Cells(cell);
            }

            (int x, int y, int z) = (cell.X, cell.Y, cell.Z);
            if (y < Layout.MinY)
            {
                return default;
            }

            // Odd worlds are rough, every third one has only heights in quarter metres.
            int rough = _seed % 2 == 0 ? Unit / 2 : 2 * Unit;
            double wave = (Math.Sin((x + _seed) * 0.31) + Math.Cos(((z * 0.9) - _seed) * 0.23)) * (_steep ? 3 : 1);
            int top = (int)(wave * 2.5 * Unit) + (Noise(x, 0, z, _seed) % rough) + (_seed % 4 == 3 && Noise(x / 5, 0, z / 5, _seed + 1) % 4 == 0 ? 5 * Unit : 0);
            top = _seed % 3 == 2 ? top & ~63 : top;
            if (_hillsOnly)
            {
                top = (int)(wave * 1.3 * Unit) + (Noise(x, 0, z, _seed) % (Unit / 5));
                return y * Unit >= top ? default : new CellInfo(_soil, default, default, 0) { Fill = (byte)Math.Min(Unit, top - (y * Unit)) };
            }

            int roll = Noise(x, y, z, _seed + 2) % 100;
            int ground = MathX.FloorDiv(top, Unit);
            if (y > ground || (y == ground && top == ground * Unit))
            {
                // Blocks on the land and in the air.
                bool on = y <= ground + 2 && Noise(x / 3, 0, z / 3, _seed + 3) % 9 == 0;
                return (on && roll < 60) || roll == 0 ? Block(roll) : default;
            }

            if (roll < 2)
            {
                return Block(roll);
            }

            bool cave = IsCave(x, y, z);
            if (cave)
            {
                return default;
            }

            MaterialId material = Noise(MathX.FloorDiv(x, 4), 0, MathX.FloorDiv(z, 4), _seed + 4) % 7 == 0 ? _sand : y < ground - 2 ? _stone : _soil;
            byte fill = y == ground ? (byte)(top - (ground * Unit)) : IsCave(x, y + 1, z) && material != _stone ? (byte)(Noise(x, y, z, _seed + 5) % 4 * 64) : (byte)0;
            return new CellInfo(material, default, default, 0) { Fill = fill };
        }

        private CellInfo Block(int roll) => new((roll % 3) switch { 0 => _stone, 1 => _glass, _ => _soil }, roll % 3 == 2 ? _soilBlock : default, default, 0);

        private bool IsCave(int x, int y, int z) => Noise(MathX.FloorDiv(x, 3), MathX.FloorDiv(y, 2), MathX.FloorDiv(z, 3), _seed + 6) % 6 == 0;

        public void Block(Int3 at, Span<SmoothCell> block)
        {
            for (int z = -1; z <= 1; z++)
            {
                for (int y = -SmoothLand.ReachY; y <= SmoothLand.ReachY; y++)
                {
                    for (int x = -1; x <= 1; x++)
                    {
                        block[SmoothLand.Index(x, y, z)] = SmoothCell.Of(Cell(new Int3(at.X + x, at.Y + y, at.Z + z)), Materials);
                    }
                }
            }
        }

        public bool Solid(Int3 cell) => throw new NotSupportedException();
        public TerrainSpan[] ColumnSpans(int x, int z) => throw new NotSupportedException();
        public RaycastHit Raycast(Double3 origin, Double3 direction, double maxDistance, MaterialFlags mask) => throw new NotSupportedException();
        public void CollectCollisionBoxes(in Aabb box, List<Aabb> output) => throw new NotSupportedException();
    }

    private static int Noise(int x, int y, int z, int seed)
    {
        uint h = (uint)((x * 73856093) ^ (y * 19349663) ^ (z * 83492791) ^ (seed * 1640531527));
        h = (h ^ (h >> 15)) * 2246822519u;
        h = (h ^ (h >> 13)) * 3266489917u;
        return (int)((h ^ (h >> 16)) & 0x7FFFFFFF);
    }

    internal readonly record struct Triangle(Double3 A, Double3 B, Double3 C, bool Land, Double3 Normal)
    {
        public bool Hit(Double3 from, Double3 way, out double distance, out bool front)
        {
            Double3 ab = Minus(B, A), ac = Minus(C, A), n = Cross(ab, ac);
            double facing = Dot(n, way);
            distance = 0;
            front = facing < 0;
            if (Math.Abs(facing) < 1e-12)
            {
                return false;
            }

            distance = Dot(n, Minus(A, from)) / facing;
            if (distance <= 0)
            {
                return false;
            }

            var p = new Double3(from.X + (way.X * distance), from.Y + (way.Y * distance), from.Z + (way.Z * distance));
            double size = Dot(n, n), slack = -1e-9 * size;
            return Dot(Cross(ab, Minus(p, A)), n) >= slack && Dot(Cross(Minus(C, B), Minus(p, B)), n) >= slack && Dot(Cross(Minus(A, C), Minus(p, C)), n) >= slack;
        }
    }

    private static Double3 Minus(Double3 a, Double3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    private static double Dot(Double3 a, Double3 b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);
    private static Double3 Cross(Double3 a, Double3 b) => new((a.Y * b.Z) - (a.Z * b.Y), (a.Z * b.X) - (a.X * b.Z), (a.X * b.Y) - (a.Y * b.X));

    /// <summary>The meshes of a box of sections as triangles in the world.</summary>
    internal sealed class Scene
    {
        private readonly Land _land;
        private readonly Int3 _low, _high; // cells
        private readonly Dictionary<Int3, List<Triangle>> _byCell = [];
        private readonly List<Triangle> _all = [];

        public Scene(Land land, Int3 first, Int3 count, int overlap)
        {
            _land = land;
            _low = new Int3(first.X * Size, first.Y * Size, first.Z * Size);
            _high = new Int3(_low.X + (count.X * Size), _low.Y + (count.Y * Size), _low.Z + (count.Z * Size));
            ForEachSection(land, first, count, overlap, null, (section, mesh) =>
            {
                Double3 origin = new(section.X * Size, section.Y * Size, section.Z * Size);
                ReadOnlySpan<SurfaceVertex> v = mesh.Surface.Vertices;
                for (int k = 0; k < v.Length; k += 4)
                {
                    Quad(At(v[k]), At(v[k + 1]), At(v[k + 2]), At(v[k + 3]), true, new Double3(v[k].NormalX, v[k].NormalY, v[k].NormalZ));
                }

                foreach (bool translucent in (ReadOnlySpan<bool>)[false, true])
                {
                    ReadOnlySpan<byte> b = translucent ? mesh.Translucent : mesh.Opaque;
                    for (int k = 0; k < b.Length; k += 4 * MeshBuffer.VertexBytes)
                    {
                        Quad(Cube(b[k..]), Cube(b[(k + 8)..]), Cube(b[(k + 16)..]), Cube(b[(k + 24)..]), false, default);
                    }
                }

                Double3 At(in SurfaceVertex p) => new(origin.X + (p.X / (double)Unit), origin.Y + (p.Y / (double)Unit), origin.Z + (p.Z / (double)Unit));
                Double3 Cube(ReadOnlySpan<byte> p) => new(origin.X + p[0], origin.Y + p[1], origin.Z + p[2]);
            });
        }

        /// <summary>Builds sections one after the other. The buffer is the same every time.</summary>
        public static void ForEachSection(Land land, Int3 first, Int3 count, int overlap, IVoxelLightQuery? light, Action<Int3, MeshBuffer> action)
        {
            var cubes = new SectionMesher(land, Layout, land.Looks, light, land.Materials);
            var surface = new SteppedMesher { Overlap = overlap };
            var input = new SectionInput();
            var mesh = new MeshBuffer();
            for (int i = 0; i < count.X * count.Y * count.Z; i++)
            {
                var section = new Int3(first.X + (i % count.X), first.Y + (i / count.X % count.Y), first.Z + (i / (count.X * count.Y)));
                cubes.Gather(section.X, section.Y, section.Z, input);
                cubes.BuildFromInput(input, mesh);
                surface.Build(new SurfaceInput(input), mesh.Surface);
                action(section, mesh);
            }
        }

        private void Quad(Double3 a, Double3 b, Double3 c, Double3 d, bool land, Double3 normal)
        {
            Add(new Triangle(a, b, c, land, normal));
            Add(new Triangle(a, c, d, land, normal));
        }

        private void Add(Triangle t)
        {
            if (Dot(Cross(Minus(t.B, t.A), Minus(t.C, t.A)), Cross(Minus(t.B, t.A), Minus(t.C, t.A))) == 0)
            {
                return; // the side of a slope can be a triangle
            }

            _all.Add(t);
            const double slack = 1e-6;
            (int x1, int y1, int z1) = (Cell(Max(t.A.X, t.B.X, t.C.X) + slack), Cell(Max(t.A.Y, t.B.Y, t.C.Y) + slack), Cell(Max(t.A.Z, t.B.Z, t.C.Z) + slack));
            for (int z = Cell(Min(t.A.Z, t.B.Z, t.C.Z) - slack); z <= z1; z++)
            {
                for (int y = Cell(Min(t.A.Y, t.B.Y, t.C.Y) - slack); y <= y1; y++)
                {
                    for (int x = Cell(Min(t.A.X, t.B.X, t.C.X) - slack); x <= x1; x++)
                    {
                        var at = new Int3(x, y, z);
                        if (!_byCell.TryGetValue(at, out List<Triangle>? list))
                        {
                            _byCell[at] = list = [];
                        }

                        list.Add(t);
                    }
                }
            }

            static double Min(double a, double b, double c) => Math.Min(a, Math.Min(b, c));
            static double Max(double a, double b, double c) => Math.Max(a, Math.Max(b, c));
        }

        private static int Cell(double v) => (int)Math.Floor(v);

        /// <summary>Triangles that look up, by the cell whose top they are. Merged tops are cut into their cells.</summary>
        public Dictionary<Int3, List<Triangle>> Tops()
        {
            var tops = new Dictionary<Int3, List<Triangle>>();
            Span<SmoothCell> block = stackalloc SmoothCell[SmoothLand.BlockCells];
            foreach (Triangle t in _all)
            {
                if (!t.Land || Cross(Minus(t.B, t.A), Minus(t.C, t.A)).Y <= 0)
                {
                    continue;
                }

                (int x0, int x1) = (Cell(Math.Min(t.A.X, Math.Min(t.B.X, t.C.X))), Cell(Math.Max(t.A.X, Math.Max(t.B.X, t.C.X))));
                (int z0, int z1) = (Cell(Math.Min(t.A.Z, Math.Min(t.B.Z, t.C.Z))), Cell(Math.Max(t.A.Z, Math.Max(t.B.Z, t.C.Z))));
                double middle = (t.A.Y + t.B.Y + t.C.Y) / 3;
                for (int z = z0; z < z1; z++)
                {
                    for (int x = x0; x < x1; x++)
                    {
                        // The highest cell whose shape has this corner height.
                        for (int y = Cell(middle) + 1; y >= Cell(middle) - 2; y--)
                        {
                            var at = new Int3(x, y, z);
                            _land.Block(at, block);
                            LandShape shape = SmoothLand.Shape(block);
                            if (_land.Looks(_land.Cell(at)).Mode == VoxelRenderMode.Surface && shape.HasTop && Fits(t.A) && Fits(t.B) && Fits(t.C))
                            {
                                if (!tops.TryGetValue(at, out List<Triangle>? list))
                                {
                                    tops[at] = list = [];
                                }

                                list.Add(t);
                                break;
                            }

                            bool Fits(Double3 p) => shape.IsFlat ? p.Y == y + (shape.H00 / (double)Unit)
                                : p.X - x is 0 or 1 && p.Z - z is 0 or 1 && p.Y == y + (shape.At((int)p.X - x, (int)p.Z - z) / (double)Unit);
                        }
                    }
                }
            }

            return tops;
        }

        /// <summary>Rays from the open. The first thing that each one meets has to be the front of a face.</summary>
        public void CheckRays(int count, int seed)
        {
            var random = new Random(seed);
            int hits = 0;
            for (int i = 0; i < count; i++)
            {
                Double3 way, from = new(In(_low.X, _high.X), i % 4 == 0 ? _high.Y - 0.01 : In(_low.Y + 2, _high.Y), In(_low.Z, _high.Z));
                var cell = new Int3(Cell(from.X), Cell(from.Y), Cell(from.Z));
                if (IsLand(cell) || IsLand(new Int3(cell.X, cell.Y - 1, cell.Z)))
                {
                    continue; // slopes can rise into this cell
                }

                if (i % 3 == 0)
                {
                    way = new Double3(random.NextDouble() - 0.5, random.NextDouble() - 0.7, random.NextDouble() - 0.5);
                }
                else
                {
                    // Past the corner of a cell that is not far away, where gaps would be.
                    var to = new Double3(Math.Floor(from.X) + random.Next(-6, 7), from.Y - (random.NextDouble() * 8), Math.Floor(from.Z) + random.Next(-6, 7));
                    double off = i % 2 == 0 ? 1e-4 : 0.02;
                    way = new Double3(to.X - from.X + ((random.NextDouble() - 0.5) * off), to.Y - from.Y, to.Z - from.Z + (i % 5 < 2 ? random.NextDouble() : (random.NextDouble() - 0.5) * off));
                }

                hits += Check(from, way) ? 1 : 0;
            }

            Assert.True(hits > count / 4, $"{hits} hits");

            double In(int low, int high) => low + (random.NextDouble() * (high - low));
            bool IsLand(Int3 cell) => !_land.Cell(cell).Material.IsAir;
        }

        /// <summary>The same from the gaps over cells that are filled up to a height at most.</summary>
        public void CheckRaysOverLowCells(int count, int height)
        {
            var random = new Random(1);
            int rays = 0, hits = 0;
            for (int i = 0; i < count; i++)
            {
                var cell = new Int3(random.Next(_low.X, _high.X), random.Next(_low.Y, _high.Y), random.Next(_low.Z, _high.Z));
                if (_land.Cell(cell).Fill is 0 || _land.Cell(cell).Fill > height)
                {
                    continue;
                }

                double y = (height + 1.0) / Unit;
                var from = new Double3(cell.X + random.NextDouble(), cell.Y + y + (random.NextDouble() * (0.999 - y)), cell.Z + random.NextDouble());
                rays++;
                hits += Check(from, new Double3(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5)) ? 1 : 0;
            }

            Assert.True(rays > count / 3 && hits > rays * 9 / 10, $"{rays} rays, {hits} hits");
        }

        private bool Check(Double3 from, Double3 way)
        {
            double length = Math.Sqrt(Dot(way, way));
            way = new Double3(way.X / length, way.Y / length, way.Z / length);
            var cell = new Int3(Cell(from.X), Cell(from.Y), Cell(from.Z));
            while (cell.X >= _low.X && cell.X < _high.X && cell.Y >= _low.Y && cell.Y < _high.Y && cell.Z >= _low.Z && cell.Z < _high.Z)
            {
                double nextX = Next(from.X, way.X, cell.X), nextY = Next(from.Y, way.Y, cell.Y), nextZ = Next(from.Z, way.Z, cell.Z);
                double end = Math.Min(nextX, Math.Min(nextY, nextZ));
                if (_byCell.TryGetValue(cell, out List<Triangle>? list))
                {
                    double nearest = double.MaxValue, front = double.MaxValue;
                    foreach (Triangle t in list)
                    {
                        if (t.Hit(from, way, out double d, out bool isFront) && d <= end + 1e-7)
                        {
                            nearest = Math.Min(nearest, d);
                            front = isFront ? Math.Min(front, d) : front;
                        }
                    }

                    if (nearest < double.MaxValue)
                    {
                        // Two faces can touch.
                        Double3 p = new(from.X + (way.X * nearest), from.Y + (way.Y * nearest), from.Z + (way.Z * nearest));
                        Assert.True(front <= nearest + 1e-6, $"a ray from {from} along {way} comes out of the land at {p}, cell {_land.Cell(cell)}");
                        return true;
                    }
                }

                cell = nextX == end ? new Int3(cell.X + Math.Sign(way.X), cell.Y, cell.Z)
                    : nextY == end ? new Int3(cell.X, cell.Y + Math.Sign(way.Y), cell.Z) : new Int3(cell.X, cell.Y, cell.Z + Math.Sign(way.Z));
            }

            return false;

            static double Next(double from, double way, int cell) => way == 0 ? double.MaxValue : ((way > 0 ? cell + 1 : cell) - from) / way;
        }
    }
}
