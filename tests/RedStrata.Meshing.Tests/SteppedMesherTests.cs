using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Meshing.Tests;

public static class SteppedMesherTests
{
    private const int Size = 16, Unit = 256;

    private static readonly WorldLayout Layout = new(-32, 48);

    [Test]
    public static void VertexHasTheDocumentedBytes()
    {
        Assert.Equal(SurfaceVertex.Bytes, Unsafe.SizeOf<SurfaceVertex>());
        var mesh = new SurfaceMesh();
        var v = new SurfaceVertex(0x0102, 0x0304, 4096, 127, -127, 0, 0xABCD, 0x5F, 9, 3, 200, 100, true);
        mesh.Quad(v, v, v, v);
        Assert.Equal("0201040300 10CDAB7F8100895F03C864".Replace(" ", ""), Convert.ToHexString(mesh.Bytes[..16]));
        Assert.Equal((0x0102, 0x0304, 4096, 127, -127, 0), (v.X, v.Y, v.Z, v.NormalX, v.NormalY, v.NormalZ));
        Assert.Equal((9, true, (byte)3, (byte)200, (byte)100), (v.Occlusion, v.Emissive, v.Tint, v.SecondLayer, v.Blend));
    }

    /// <summary>Land of full cells looks as the same land made of cubes, and other cubes do not notice the difference.</summary>
    [Test]
    public static void FullCellsLookLikeCubes()
    {
        for (int seed = 0; seed < 12; seed++)
        {
            int density = 2 + (seed % 5);
            var world = new FakeWorld((x, y, z) => (Noise(x, y, z, seed) % 8 < density) ? (ushort)(1 + (Noise(z, x, y, seed + 99) % 7)) : (ushort)0);
            var light = new NoiseLight(seed);
            var cubes = new MeshBuffer();
            var both = new MeshBuffer();
            new SectionMesher(world, Layout, FakeWorld.Resolve, light).Build(0, 0, 0, cubes);
            Build(world, AsLand, light, both);
            Assert.True(both.Surface.VertexCount > 0 && both.Surface.Vertices.Length % 4 == 0);

            Dictionary<(int, int, int, int), string> expected = CubeFaces(cubes.Opaque), found = CubeFaces(both.Opaque);
            foreach ((var at, string face) in SurfaceFaces(both.Surface))
            {
                Assert.True(found.TryAdd(at, face), $"{at} twice");
            }

            Assert.Equal(expected.Count, found.Count);
            foreach ((var at, string face) in expected)
            {
                Assert.Equal(face, found[at], $"{at}, seed {seed}");
            }

            Assert.True(cubes.Translucent.SequenceEqual(both.Translucent));
        }

        static VoxelAppearance AsLand(in CellInfo cell)
        {
            VoxelAppearance look = FakeWorld.Resolve(cell);
            return look.Mode == VoxelRenderMode.Opaque ? look with { Mode = VoxelRenderMode.Surface } : look;
        }
    }

    /// <summary>Every open face of random land is covered once, and nothing else is.</summary>
    [Test]
    public static void OpenFacesAreCoveredExactlyOnce()
    {
        for (int seed = 0; seed < 10; seed++)
        {
            // Mostly columns of land with caves, some cubes, and in odd seeds only heights in quarter metres, so that faces merge.
            int grid = seed % 2 == 0 ? 1 : 64;
            var world = new FakeWorld((x, y, z) =>
            {
                int top = (4 * Unit) + (Noise(x / 2, 0, z / 2, seed) % (8 * Unit) / grid * grid);
                int cave = Noise(x / 3, y / 2, z / 3, seed + 7) % 5;
                bool above = y + 1 < top / Unit && Noise(x / 3, (y + 1) / 2, z / 3, seed + 7) % 5 != 0;
                if (Noise(x, y, z, seed + 3) % 40 == 0)
                {
                    return Cell((ushort)(1 + (Noise(x, y, z, seed + 4) % 2)), 0); // a cube of rock or water, also in the air
                }

                if (y > top / Unit || cave == 0)
                {
                    return default;
                }

                if (y == top / Unit)
                {
                    return top % Unit == 0 ? default : Cell(10, (byte)(top % Unit));
                }

                return Cell(10, above || y + 1 == top / Unit ? (byte)0 : (byte)(Noise(x, y, z, seed + 5) % 4 * 64));
            });
            for (int section = 0; section < 3; section++)
            {
                var mesh = new MeshBuffer();
                Build(world, Resolve, null, mesh, section - 1, section, 1 - section);
                CheckCover(world, mesh.Surface, new Int3((section - 1) * Size, section * Size, (1 - section) * Size), $"seed {seed}, section {section}");
            }
        }
    }

    [Test]
    public static void StepsMerge()
    {
        // A flat field half a metre above the grid in a corner of higher land: 1 top; the wall behind it is one quad for each side.
        var world = new FakeWorld((x, y, z) =>
        {
            int top = x < 0 || z < 0 ? 12 * Unit : (4 * Unit) + 128;
            return y < top / Unit ? Cell(10, 0) : y == top / Unit && top % Unit != 0 ? Cell(10, (byte)(top % Unit)) : default;
        });
        var mesh = new MeshBuffer();
        Build(world, Resolve, null, mesh);
        Assert.Equal(0, mesh.OpaqueVertexCount);
        var tops = new List<int>();
        for (int i = 0; i < mesh.Surface.VertexCount; i += 4)
        {
            SurfaceVertex v = mesh.Surface.Vertices[i];
            Assert.Equal((127, (4 * Unit) + 128), (v.NormalY, v.Y));
            tops.Add(Area(WithoutOverlap(mesh.Surface).AsSpan(i, 4)));
        }

        // The rows beside the walls are darker and stay single cells.
        tops.Sort();
        Assert.Equal(15 * 15, tops[^1]);
        Assert.Equal(1 + 31, tops.Count);

        static int Area(ReadOnlySpan<SurfaceVertex> q) => Math.Abs((q[2].X - q[0].X) * (q[2].Z - q[0].Z)) / (Unit * Unit);
    }

    [Test]
    public static void LowStepsAreDarkenedLittle()
    {
        // The land rises at x = 8 by a quarter of a metre.
        var world = new FakeWorld((x, y, z) => y < 4 ? Cell(10, 0) : y == 4 ? Cell(10, x < 8 ? (byte)64 : (byte)128) : default);
        var mesh = new MeshBuffer();
        Build(world, Resolve, null, mesh);
        int low = SurfaceVertex.Open, side = 0;
        foreach (SurfaceVertex v in WithoutOverlap(mesh.Surface))
        {
            if (v.NormalY == 127 && v.Y == (4 * Unit) + 64)
            {
                low = Math.Min(low, v.Occlusion);
            }

            if (v.NormalX == -127)
            {
                Assert.Equal(8 * Unit, v.X);
                Assert.True(v.Y is (4 * Unit) + 64 or (4 * Unit) + 128);
                Assert.Equal(v.Y == (4 * Unit) + 64 ? 5 : SurfaceVertex.Open, v.Occlusion);
                side++;
            }
        }

        Assert.Equal(SurfaceVertex.Open - 3, low); // a wall of a whole metre takes 10
        Assert.True(side > 0);
    }

    [Test]
    public static void GapUnderAWallIsLit()
    {
        // A cube hangs over land that is half a metre lower than the cube. The top of the land has the light of its own cell.
        var world = new FakeWorld((x, y, z) => y < 4 ? Cell(10, 0) : y == 4 ? Cell(10, 128) : y == 5 ? Cell(1, 0) : default);
        var mesh = new MeshBuffer();
        Build(world, Resolve, new LayerLight(4, 0x37), mesh);
        Assert.Equal(4, mesh.Surface.VertexCount);
        Assert.Equal((4 * Unit) + 128, mesh.Surface.Vertices[0].Y);
        Assert.Equal(0x37, mesh.Surface.Vertices[0].Light);
        Assert.Equal(8, mesh.OpaqueVertexCount); // the cubes show their undersides too
    }

    [Test]
    public static void InputIsReusedWithoutOldFills()
    {
        byte fill = 100;
        ushort material = 10;
        var world = new FakeWorld((x, y, z) => y < 4 ? Cell(1, 0) : y == 4 ? Cell(material, fill) : default);
        var mesher = new SectionMesher(world, Layout, Resolve);
        var input = new SectionInput();
        mesher.Gather(0, 0, 0, input);
        var view = new SurfaceInput(input);
        Assert.True(input.HasSurface);
        Assert.Equal((100, 100, false), (view.Fill(3, 4, 3), view.Height(-1, 4, 16), view.IsFull(3, 4, 3)));
        fill = 0;
        mesher.Gather(0, 0, 0, input);
        Assert.Equal((0, Unit, true), (view.Fill(3, 4, 3), view.Height(3, 4, 3), view.IsFull(3, 4, 3)));
        (material, fill) = (2, 100);
        mesher.Gather(0, 0, 0, input);
        Assert.False(input.HasSurface);
        Assert.Equal((0, 0), (view.Fill(3, 4, 3), view.Height(3, 4, 3)));
    }

    [Test]
    public static void BuildAllocatesNothing()
    {
        var world = new FakeWorld((x, y, z) => y < 5 ? Cell(10, y == 4 ? (byte)(1 + (Noise(x, 0, z, 1) % 255)) : (byte)0) : default);
        var input = new SectionInput();
        new SectionMesher(world, Layout, Resolve).Gather(0, 0, 0, input);
        var mesher = new SteppedMesher();
        var mesh = new SurfaceMesh();
        mesher.Build(new SurfaceInput(input), mesh);
        mesh.Clear();
        long before = GC.GetAllocatedBytesForCurrentThread();
        mesher.Build(new SurfaceInput(input), mesh);
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private static CellInfo Cell(ushort material, byte fill) => new(new MaterialId(material), default, default, 0) { Fill = fill };

    /// <summary>As the fake world, and material 10 is land.</summary>
    private static VoxelAppearance Resolve(in CellInfo cell) =>
        cell.Material.Value == 10 ? new VoxelAppearance(VoxelRenderMode.Surface, 10, 11, 12) : FakeWorld.Resolve(cell);

    private static void Build(FakeWorld world, AppearanceResolver looks, IVoxelLightQuery? light, MeshBuffer mesh, int cx = 0, int sy = 0, int cz = 0)
    {
        var input = new SectionInput();
        var mesher = new SectionMesher(world, Layout, looks, light);
        mesher.Gather(cx, sy, cz, input);
        mesher.BuildFromInput(input, mesh);
        new SteppedMesher().Build(new SurfaceInput(input), mesh.Surface);
    }

    private static int Noise(int x, int y, int z, int seed)
    {
        uint h = (uint)((x * 73856093) ^ (y * 19349663) ^ (z * 83492791) ^ (seed * 1640531527));
        h = (h ^ (h >> 15)) * 2246822519u;
        h = (h ^ (h >> 13)) * 3266489917u;
        return (int)((h ^ (h >> 16)) & 0x7FFFFFFF);
    }

    /// <summary>Every quad is larger than what it covers by one unit on each side. Takes that away.</summary>
    private static SurfaceVertex[] WithoutOverlap(SurfaceMesh mesh)
    {
        SurfaceVertex[] vertices = mesh.Vertices.ToArray();
        for (int i = 0; i < vertices.Length; i += 4)
        {
            SurfaceVertex a = vertices[i], c = vertices[i + 2]; // opposite corners
            for (int k = i; k < i + 4; k++)
            {
                SurfaceVertex v = vertices[k];
                vertices[k] = new SurfaceVertex(Inwards(v.X, a.X, c.X), Inwards(v.Y, a.Y, c.Y), Inwards(v.Z, a.Z, c.Z),
                    v.NormalX, v.NormalY, v.NormalZ, v.Layer, v.Light, v.Occlusion, v.Tint, emissive: v.Emissive);
            }
        }

        return vertices;

        static int Inwards(int at, int from, int to) => from == to ? at : at + (at == Math.Min(from, to) ? 1 : -1);
    }

    /// <summary>Compares the quads with the land, looked at in steps of 1/256 m.</summary>
    private static void CheckCover(FakeWorld world, SurfaceMesh mesh, Int3 origin, string what)
    {
        var covered = new Dictionary<(int Normal, int Plane, int U, int V), int>(); // sides by unit of height, tops and bottoms by cell
        SurfaceVertex[] vertices = WithoutOverlap(mesh);
        for (int i = 0; i < vertices.Length; i += 4)
        {
            ReadOnlySpan<SurfaceVertex> q = vertices.AsSpan(i, 4);
            (int minX, int maxX) = Range(q, static v => v.X);
            (int minY, int maxY) = Range(q, static v => v.Y);
            (int minZ, int maxZ) = Range(q, static v => v.Z);
            int axis = q[0].NormalX != 0 ? 0 : q[0].NormalY != 0 ? 1 : 2;
            int sign = Math.Sign(q[0].NormalX + q[0].NormalY + q[0].NormalZ);
            int normal = (axis * 2) + (sign < 0 ? 1 : 0);
            Int3 a = new(q[1].X - q[0].X, q[1].Y - q[0].Y, q[1].Z - q[0].Z), b = new(q[2].X - q[0].X, q[2].Y - q[0].Y, q[2].Z - q[0].Z);
            long cross = axis switch { 0 => ((long)a.Y * b.Z) - ((long)a.Z * b.Y), 1 => ((long)a.Z * b.X) - ((long)a.X * b.Z), _ => ((long)a.X * b.Y) - ((long)a.Y * b.X) };
            Assert.True(cross * sign > 0, $"{what}: the quad at {q[0]} faces the wrong way");
            Assert.Equal((ushort)(axis != 1 ? 11 : sign > 0 ? 10 : 12), q[0].Layer);
            Assert.Equal(0, (axis == 0 ? maxX - minX : axis == 1 ? maxY - minY : maxZ - minZ), what);
            if (axis == 1)
            {
                for (int x = minX / Unit; x < maxX / Unit; x++)
                {
                    for (int z = minZ / Unit; z < maxZ / Unit; z++)
                    {
                        Cover(normal, minY, x, z);
                    }
                }

                continue;
            }

            for (int u = (axis == 0 ? minZ : minX) / Unit; u < (axis == 0 ? maxZ : maxX) / Unit; u++)
            {
                for (int y = minY; y < maxY; y++)
                {
                    Cover(normal, (axis == 0 ? minX : minZ) / Unit, u, y);
                }
            }
        }

        int open = 0;
        for (int x = 0; x < Size; x++)
        {
            for (int y = 0; y < Size; y++)
            {
                for (int z = 0; z < Size; z++)
                {
                    int height = Height(x, y, z, out bool land);
                    if (!land)
                    {
                        continue;
                    }

                    Check(!Solid(x, (y * Unit) + height, z), 2, (y * Unit) + height, x, z);
                    Check(!Solid(x, (y * Unit) - 1, z), 3, y * Unit, x, z);
                    for (int h = y * Unit; h < (y * Unit) + height; h++)
                    {
                        Check(!Solid(x + 1, h, z), 0, x + 1, z, h);
                        Check(!Solid(x - 1, h, z), 1, x, z, h);
                        Check(!Solid(x, h, z + 1), 4, z + 1, x, h);
                        Check(!Solid(x, h, z - 1), 5, z, x, h);
                    }
                }
            }
        }

        Assert.Equal(open, covered.Count, $"{what}: quads where no face is open");

        void Cover(int normal, int plane, int u, int v)
        {
            Assert.True(covered.TryAdd((normal, plane, u, v), 1), $"{what}: covered twice, normal {normal}, plane {plane}, {u}, {v}");
        }

        void Check(bool expected, int normal, int plane, int u, int v)
        {
            if (expected)
            {
                open++;
                Assert.True(covered.ContainsKey((normal, plane, u, v)), $"{what}: hole, normal {normal}, plane {plane}, {u}, {v}");
            }
        }

        bool Solid(int x, int h, int z) => (h & (Unit - 1)) < Height(x, h >> 8, z, out _);

        int Height(int x, int y, int z, out bool land)
        {
            CellInfo cell = Layout.ContainsY(origin.Y + y) ? world.Cell(origin + new Int3(x, y, z)) : default;
            land = cell.Material.Value == 10;
            return land ? (cell.Fill == 0 ? Unit : cell.Fill) : cell.Material.Value == 1 ? Unit : 0;
        }
    }

    private static (int Min, int Max) Range(ReadOnlySpan<SurfaceVertex> quad, Func<SurfaceVertex, int> of)
    {
        (int min, int max) = (int.MaxValue, int.MinValue);
        foreach (SurfaceVertex v in quad)
        {
            (min, max) = (Math.Min(min, of(v)), Math.Max(max, of(v)));
        }

        return (min, max);
    }

    /// <summary>All faces of one cell each, with the values of their corners.</summary>
    private static Dictionary<(int Normal, int X, int Y, int Z), string> CubeFaces(ReadOnlySpan<byte> mesh)
    {
        var quads = new List<(int X, int Y, int Z, int Normal, int Occlusion, int Light, int Look)>();
        for (int at = 0; at < mesh.Length; at += MeshBuffer.VertexBytes)
        {
            ReadOnlySpan<byte> v = mesh.Slice(at, MeshBuffer.VertexBytes);
            quads.Add((v[0], v[1], v[2], v[3] & 7, ((v[3] >> 3) & 3) * 5, v[6], v[4] | (v[5] << 8) | (v[7] << 16) | ((v[3] >> 7) << 24)));
        }

        return Faces(quads);
    }

    private static Dictionary<(int Normal, int X, int Y, int Z), string> SurfaceFaces(SurfaceMesh mesh)
    {
        var quads = new List<(int X, int Y, int Z, int Normal, int Occlusion, int Light, int Look)>();
        foreach (SurfaceVertex v in WithoutOverlap(mesh))
        {
            int normal = v.NormalX != 0 ? (v.NormalX > 0 ? 0 : 1) : v.NormalY != 0 ? (v.NormalY > 0 ? 2 : 3) : v.NormalZ > 0 ? 4 : 5;
            Assert.Equal((0, 0, 0), (v.X % Unit, v.Y % Unit, v.Z % Unit));
            quads.Add((v.X / Unit, v.Y / Unit, v.Z / Unit, normal, v.Occlusion, v.Light, v.Layer | (v.Tint << 16) | (v.Emissive ? 1 << 24 : 0)));
        }

        return Faces(quads);
    }

    private static Dictionary<(int Normal, int X, int Y, int Z), string> Faces(List<(int X, int Y, int Z, int Normal, int Occlusion, int Light, int Look)> v)
    {
        var faces = new Dictionary<(int, int, int, int), string>();
        for (int i = 0; i < v.Count; i += 4)
        {
            if (v[i].Normal > 5)
            {
                continue; // plants
            }

            (int x0, int y0, int z0) = (int.MaxValue, int.MaxValue, int.MaxValue);
            (int x1, int y1, int z1) = (0, 0, 0);
            for (int k = i; k < i + 4; k++)
            {
                (x0, y0, z0) = (Math.Min(x0, v[k].X), Math.Min(y0, v[k].Y), Math.Min(z0, v[k].Z));
                (x1, y1, z1) = (Math.Max(x1, v[k].X), Math.Max(y1, v[k].Y), Math.Max(z1, v[k].Z));
            }

            bool single = (x1 - x0) + (y1 - y0) + (z1 - z0) == 2 && x1 - x0 < 2 && y1 - y0 < 2;
            var corners = new List<string>();
            for (int k = i; k < i + 4; k++)
            {
                // The first corner says how the quad is cut.
                corners.Add(single ? $"{v[k].X - x0}{v[k].Y - y0}{v[k].Z - z0}:{v[k].Occlusion},{v[k].Light:X2}" : $"{v[k].Occlusion},{v[k].Light:X2}");
            }

            bool even = v[i].Occlusion == v[i + 1].Occlusion && v[i].Occlusion == v[i + 2].Occlusion && v[i].Occlusion == v[i + 3].Occlusion
                && v[i].Light == v[i + 1].Light && v[i].Light == v[i + 2].Light && v[i].Light == v[i + 3].Light;
            string face = $"{v[i].Look:X} " + (even ? $"{v[i].Occlusion},{v[i].Light:X2}" : string.Join(' ', corners));
            for (int x = x0; x < Math.Max(x1, x0 + 1); x++)
            {
                for (int y = y0; y < Math.Max(y1, y0 + 1); y++)
                {
                    for (int z = z0; z < Math.Max(z1, z0 + 1); z++)
                    {
                        Assert.True(faces.TryAdd((v[i].Normal, x, y, z), face), $"{v[i].Normal} at {x}, {y}, {z} twice");
                    }
                }
            }
        }

        return faces;
    }

    private sealed class NoiseLight(int seed) : IVoxelLightQuery
    {
        public byte LightAt(Int3 cell) => (byte)Noise(cell.X >> 1, cell.Y >> 1, cell.Z >> 1, seed + 50);
    }

    private sealed class LayerLight(int y, byte value) : IVoxelLightQuery
    {
        public byte LightAt(Int3 cell) => cell.Y == y ? value : (byte)0;
    }
}
