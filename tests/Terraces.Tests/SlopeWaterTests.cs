using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Meshing;
using RedStrata.Testing;
using RedStrata.World;

namespace Terraces.Tests;

public sealed class SlopeWaterTests
{
    private const int Side = Water.Side;
    private const int Unit = 256;

    /// <summary>Top and water depth of a column, by its place in the world.</summary>
    private delegate (int Top, int Depth) Shape(int x, int z);

    [Test]
    public void ALakeAtRestIsOnePlaneThatReachesIntoTheShore()
    {
        const int level = 2000;
        Built lake = Make(default, Bowl(8, 8, level));
        foreach (SurfaceVertex v in lake.Surface()) Assert.Equal(level, v.Y, $"at {v.X}, {v.Z}");

        // Every point of the ground below the level is under a quad.
        for (int z = 8; z < Side * Unit; z += 32)
        {
            for (int x = 8; x < Side * Unit; x += 32)
            {
                if (lake.GroundAt(x, z) < level) Assert.True(lake.SurfaceAt(x, z) is not null, $"covered at {x}, {z}");
            }
        }

        Assert.Equal((byte)0, lake.Surface()[0].Blend, "nothing is deep far from the middle");
    }

    [Test]
    public void APondOnSmoothLandIsFlatAndCoversItsShore()
    {
        using var land = new TestLand(60, 60, smooth: true);
        land.Stroke(Tool.Dig, 60, 60, 13);
        land.Stroke(Tool.Dig, 60, 60, 9);
        land.Stroke(Tool.Dig, 60, 60, 5);
        land.Works.Place(Source.Spring, 60, 60);
        land.Run(40, 60, 60);
        land.Works.Place(Source.None, 60, 60);
        land.Run(900, 60, 60);
        Water water = land.Village.Water;
        Assert.Equal(0, water.AwakeChunks, "rest");

        int level = land.Height(60, 60).Raw + (water.DepthAt(60, 60) / (Water.Metre / Unit));
        Assert.True(water.DepthAt(60, 60) > Water.Metre / 4, "there is a pond");

        var meshes = new Dictionary<ChunkPos, SurfaceMesh>();
        var builder = new SlopeWater();
        int[] tops = new int[SlopeWater.Columns], depths = new int[SlopeWater.Columns];
        for (int cz = 2; cz <= 5; cz++)
        {
            for (int cx = 2; cx <= 5; cx++)
            {
                var pos = new ChunkPos(cx, cz);
                var ground = new SlopeGround();
                var mesh = new SurfaceMesh();
                SlopeWater.Read(land.World.Voxels, water, pos, tops, depths);
                ground.Update(land.World.Voxels, pos, tops);
                builder.Build(tops, depths, ground.Corners, mesh);
                meshes.Add(pos, mesh);
                foreach (SurfaceVertex v in mesh.Vertices)
                {
                    if (v.NormalY == 127) Assert.True(v.Y <= level + 8, $"no water above the level: {v} in {pos}");
                }
            }
        }

        // A walk over a fine grid through all that lies below the level and hangs together with the middle of the pond.
        const int step = 64;
        var seen = new HashSet<(int X, int Z)> { (60 * Unit, 60 * Unit) };
        var open = new Queue<(int X, int Z)>(seen);
        int shore = 0;
        while (open.TryDequeue(out (int X, int Z) at))
        {
            (int px, int pz) = (at.X + 13, at.Z + 29); // Not on an edge of a column.
            double height = Ground(land, px, pz);
            int chunkSize = Side * Unit;
            var pos = new ChunkPos(px / chunkSize, pz / chunkSize);
            Assert.True(meshes.TryGetValue(pos, out SurfaceMesh? mesh), "the pond is small");
            double? surface = SurfaceAt(mesh!, px % chunkSize, pz % chunkSize);
            if (height >= level - 16)
            {
                if (surface is double above && height > level + 8) Assert.True(above < height, $"under the ground at {px}, {pz}");
                continue; // The shore.
            }

            // Where a dry column beside is a hollow, its slope is not a part of the pond.
            bool wet = water.DepthAt(px / Unit, pz / Unit) >= Water.Visible;
            if (!wet && IsBesideHollow(px / Unit, pz / Unit)) continue;
            Assert.True(surface is not null, $"covered at {px / 256.0}, {pz / 256.0}: ground {height}, level {level}");
            Assert.Near(level, surface!.Value, 8, $"flat at {px / 256.0}, {pz / 256.0}");
            if (water.DepthAt(px / Unit, pz / Unit) < Water.Visible) shore++;
            foreach ((int X, int Z) next in new[] { (at.X - step, at.Z), (at.X + step, at.Z), (at.X, at.Z - step), (at.X, at.Z + step) })
            {
                if (seen.Add(next)) open.Enqueue(next);
            }
        }

        Assert.True(shore > 0, "the water reaches into dry columns");

        // A dry column below the level: water does not flow across corners, so the simulation can leave one beside the pond.
        bool IsHollow(int x, int z) => water.DepthAt(x, z) < Water.Visible && land.Height(x, z).Raw < level - 16;

        bool IsBesideHollow(int x, int z)
        {
            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (IsHollow(x + dx, z + dz)) return true;
                }
            }

            return false;
        }
    }

    [Test]
    public void TwoChunksAgreeAtTheirBorder()
    {
        // A slope with water everywhere, and a lake that lies on the border.
        foreach (Shape shape in new[] { (Shape)((x, z) => (3000 - (x * 40) + ((z % 3) * 30), 60 + (((x + z) % 4) * 20))), Bowl(16, 8, 2000) })
        {
            Built left = Make(new ChunkPos(0, 0), shape), right = Make(new ChunkPos(1, 0), shape);
            var heights = new Dictionary<int, int>();
            foreach (SurfaceVertex v in left.Surface())
            {
                if (v.X == Side * Unit) heights[v.Z] = v.Y;
            }

            int shared = 0;
            foreach (SurfaceVertex v in right.Surface())
            {
                if (v.X != 0 || !heights.TryGetValue(v.Z, out int y)) continue;
                Assert.Equal(y, v.Y, $"at z {v.Z}");
                shared++;
            }

            Assert.True(shared > 4, "they meet");
        }
    }

    [Test]
    public void AStreamDoesNotHangBesideALowerDryColumn()
    {
        const int depth = 50;
        Built stream = Make(default, (x, z) =>
        {
            int top = 4000 - (x * 60);
            return z switch
            {
                7 or 8 => (top, depth),
                9 => (top - 100, 0), // Lower, but not by a metre.
                _ => (top + 100, 0),
            };
        });

        IReadOnlyList<SurfaceVertex> surface = stream.Surface();
        Assert.True(surface.Count >= 2 * Side * 4, "the stream is drawn");
        for (int i = 0; i < surface.Count; i++)
        {
            SurfaceVertex v = surface[i];
            if (v.X is > 0 and < Side * Unit && v.Z == 9 * Unit) Assert.True(v.Y - stream.CornerGround(v.X, v.Z) <= depth, $"{v}");
        }
    }

    [Test]
    public void ACliffGivesAFall()
    {
        // Water that goes on below the cliff, and dry land below it.
        foreach (int below in new[] { 100, 0 })
        {
            Built fall = Make(default, (x, z) => x < 8 ? (2000, 100) : (1000, below));
            int quads = 0;
            ReadOnlySpan<SurfaceVertex> all = fall.Mesh.Vertices;
            for (int i = 0; i < all.Length; i += 4)
            {
                if (all[i].NormalX != 127 || all[i].X != 8 * Unit) continue;
                Assert.Equal((byte)1, all[i].SecondLayer, "a fall");
                Assert.Equal(2100, all[i].Y);
                Assert.Equal(1000 + below, all[i + 1].Y);
                Assert.Equal((8 * Unit) + 16, all[i + 1].X, "it leans out of the wall");
                quads++;
            }

            Assert.Equal(Side, quads, $"one for each column, with {below} below");
        }
    }

    [Test]
    public void AStreamBetweenHighBanksFallsOnlyOverCliffs()
    {
        Assert.Equal(4, Falls(Unit), "one for each step of a metre, with that at the end of the chunk");
        Assert.Equal(0, Falls(Unit / 2), "over lower steps the ground slopes, and the stream with it");

        static int Falls(int step)
        {
            const int depth = 20;
            Shape shape = (x, z) => z == 7 ? (3000 - (MathX.FloorDiv(x, 4) * step), depth) : (3400, 0);
            ReadOnlySpan<SurfaceVertex> all = Make(default, shape).Mesh.Vertices;
            int falls = 0;
            for (int i = 0; i < all.Length; i += 4)
            {
                if (all[i].SecondLayer == 1) falls++;
                if (all[i].NormalY != 127) Assert.True(all[i].SecondLayer == 1, $"no other step in the stream: {all[i]}");
            }

            return falls;
        }
    }

    [Test]
    public void AWetBankIsOneSurfaceUpToTheCliff()
    {
        // The bank goes down along Z, and beside it lies a deep ditch. Both are wet.
        Shape shape = (x, z) => x >= 8 ? (5000 - (z * 100), 20) : (1000, 20);
        int falls = 0;
        foreach (SurfaceVertex v in Make(default, shape).Mesh.Vertices)
        {
            Assert.True(v.NormalZ == 0, $"no step in the bank or in the ditch: {v}");
            if (v.SecondLayer == 1) falls++;
        }

        Assert.Equal(Side * 4, falls, "a fall for each column at the cliff");
    }

    [Test]
    public void VerticesStayInTheirRange()
    {
        Built deep = Make(new ChunkPos(-3, -2), (x, z) => ((x & 1) == 0 ? -8192 : 16000, ((x + z) % 3) == 0 ? 0 : 25600));
        Assert.True(deep.Mesh.VertexCount > 0, "there is water");
        foreach (SurfaceVertex v in deep.Mesh.Vertices)
        {
            Assert.True(v.X is >= -16 and <= (Side * Unit) + 16 && v.Z is >= -16 and <= (Side * Unit) + 16, $"{v}");
            Assert.True(v.Y is >= -8192 and <= short.MaxValue, $"{v}");
        }
    }

    /// <summary>A round hollow with a lake at rest in it.</summary>
    private static Shape Bowl(int middleX, int middleZ, int level) => (x, z) =>
    {
        int top = level - 300 + (((x - middleX) * (x - middleX)) + ((z - middleZ) * (z - middleZ))) * 12;
        return (top, level - top >= 8 ? level - top : 0);
    };

    private static Built Make(ChunkPos chunk, Shape shape)
    {
        var built = new Built();
        for (int z = -1; z <= Side; z++)
        {
            for (int x = -1; x <= Side; x++)
            {
                int i = SlopeWater.Index(x, z);
                (int wx, int wz) = ((chunk.X * Side) + x, (chunk.Z * Side) + z);
                (built.Tops[i], built.Depths[i]) = shape(wx, wz);
                built.Ground[i] = new GroundCorners(Corner(shape, wx, wz, wx, wz), Corner(shape, wx, wz, wx + 1, wz),
                    Corner(shape, wx, wz, wx, wz + 1), Corner(shape, wx, wz, wx + 1, wz + 1));
            }
        }

        new SlopeWater().Build(built.Tops, built.Depths, built.Ground, built.Mesh);
        return built;
    }

    /// <summary>The rule of smooth land: the mean of the tops that are joined with this one around the corner by steps lower than a metre.</summary>
    private static int Corner(Shape shape, int x, int z, int cornerX, int cornerZ)
    {
        ReadOnlySpan<(int X, int Z)> ring = [(-1, -1), (0, -1), (0, 0), (-1, 0)];
        Span<int> tops = stackalloc int[4];
        int own = 0;
        for (int i = 0; i < 4; i++)
        {
            tops[i] = shape(cornerX + ring[i].X, cornerZ + ring[i].Z).Top;
            if ((cornerX + ring[i].X, cornerZ + ring[i].Z) == (x, z)) own = i;
        }

        (int sum, int count) = (tops[own], 1);
        int ahead = own;
        for (; count < 4 && Math.Abs(tops[ahead] - tops[(ahead + 1) & 3]) < Unit; count++) sum += tops[ahead = (ahead + 1) & 3];
        for (int back = own; count < 4 && Math.Abs(tops[back] - tops[(back + 3) & 3]) < Unit; count++) sum += tops[back = (back + 3) & 3];
        return MathX.FloorDiv((2 * sum) + count, 2 * count);
    }

    /// <summary>Height of the real ground at a point in 1/256 m.</summary>
    private static double Ground(TestLand land, int x, int z) =>
        Heights.At(land.World.Voxels, x / 256.0, z / 256.0) is double metres ? metres * 256 : throw new InvalidOperationException("No land.");

    /// <summary>Height of the surface at a point of a mesh, on the two triangles of the quad that is there.</summary>
    private static double? SurfaceAt(SurfaceMesh mesh, int x, int z)
    {
        ReadOnlySpan<SurfaceVertex> all = mesh.Vertices;
        for (int i = 0; i < all.Length; i += 4)
        {
            if (all[i].NormalY != 127) continue;
            if (Triangle(all[i], all[i + 1], all[i + 2], x, z) is double first) return first;
            if (Triangle(all[i], all[i + 2], all[i + 3], x, z) is double second) return second;
        }

        return null;
    }

    private static double? Triangle(in SurfaceVertex a, in SurfaceVertex b, in SurfaceVertex c, int x, int z)
    {
        double whole = ((b.Z - c.Z) * (double)(a.X - c.X)) + ((c.X - b.X) * (double)(a.Z - c.Z));
        double u = (((b.Z - c.Z) * (double)(x - c.X)) + ((c.X - b.X) * (double)(z - c.Z))) / whole;
        double v = (((c.Z - a.Z) * (double)(x - c.X)) + ((a.X - c.X) * (double)(z - c.Z))) / whole;
        return u >= 0 && v >= 0 && u + v <= 1 ? (u * a.Y) + (v * b.Y) + ((1 - u - v) * c.Y) : null;
    }

    /// <summary>The columns of one chunk and the mesh that was made from them.</summary>
    private sealed class Built
    {
        public readonly int[] Tops = new int[SlopeWater.Columns], Depths = new int[SlopeWater.Columns];
        public readonly GroundCorners[] Ground = new GroundCorners[SlopeWater.Columns];
        public readonly SurfaceMesh Mesh = new();

        /// <summary>The vertices of the quads that face up.</summary>
        public IReadOnlyList<SurfaceVertex> Surface()
        {
            var surface = new List<SurfaceVertex>();
            foreach (SurfaceVertex v in Mesh.Vertices)
            {
                if (v.NormalY == 127) surface.Add(v);
            }

            return surface;
        }

        public double? SurfaceAt(int x, int z) => SlopeWaterTests.SurfaceAt(Mesh, x, z);

        /// <summary>The ground at a grid corner, on the column that ends there.</summary>
        public int CornerGround(int x, int z) => Ground[SlopeWater.Index((x / Unit) - 1, (z / Unit) - 1)].H11;

        /// <summary>The ground at a point, taken flat across each half of a column.</summary>
        public double GroundAt(int x, int z)
        {
            GroundCorners g = Ground[SlopeWater.Index(x / Unit, z / Unit)];
            (double fx, double fz) = ((x % Unit) / 256.0, (z % Unit) / 256.0);
            if (Math.Abs(g.H00 - g.H11) <= Math.Abs(g.H10 - g.H01))
            {
                return fx >= fz ? g.H00 + ((g.H10 - g.H00) * fx) + ((g.H11 - g.H10) * fz) : g.H00 + ((g.H01 - g.H00) * fz) + ((g.H11 - g.H01) * fx);
            }

            return fx + fz <= 1 ? g.H00 + ((g.H10 - g.H00) * fx) + ((g.H01 - g.H00) * fz) : g.H11 + ((g.H01 - g.H11) * (1 - fx)) + ((g.H10 - g.H11) * (1 - fz));
        }
    }
}
