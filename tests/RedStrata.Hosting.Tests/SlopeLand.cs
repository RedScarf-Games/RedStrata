using System;
using System.Collections.Generic;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Physics;
using RedStrata.Physics.Character;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Hosting.Tests;

/// <summary>Smooth land for tests of movement: the height of each column comes from a function, in 1/256 m.</summary>
internal sealed class SlopeLand
{
    private const MaterialFlags Ground = MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision;
    private readonly List<Aabb> _scratch = new();

    public readonly MaterialId Soil, Stone;
    public readonly BlockStateId Block;
    public readonly VoxelWorld World;
    public readonly VoxelCollisionSource Collision;

    private sealed class Field(MaterialId soil, Func<int, int, int> height) : IBaseField
    {
        public GeneratorKey Key => new("test:slopes", 1);

        public void SampleColumn(int x, int z, ref ColumnSample sample)
        {
            sample.Clear();
            sample.Surface = new Fixed(height(x, z));
        }

        public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample) => y < sample.Surface.CeilCell ? soil : default;

        public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => default;
    }

    public SlopeLand(Func<int, int, int> height, bool smooth = true)
    {
        var registry = new MaterialRegistry();
        Soil = registry.RegisterMaterial("test:soil", Ground | MaterialFlags.Layered | (smooth ? MaterialFlags.Smooth : default));
        Stone = registry.RegisterMaterial("test:stone", Ground);
        Block = registry.RegisterBlockState("test:block", Stone);
        registry.Freeze();
        World = new VoxelWorld(new WorldLayout(-32, 96), registry, new Field(Soil, height));
        Collision = new VoxelCollisionSource(World);
    }

    /// <summary>Hills whose neighbours differ by less than 1 m, or by more here and there when they are rough.</summary>
    public static int Hills(int x, int z, double high, double rough) =>
        (int)Math.Floor(((Noise.Value2(9, x / 13.0, z / 13.0) * high) + ((Hash64.Mix(Hash64.Mix(5, x), z) & 1023) / 1024.0 * rough)) * 256);

    /// <summary>Height of the triangles under a point, looked for from the top of the world.</summary>
    public double Top(double x, double z)
    {
        int cx = MathX.FloorToInt(x), cz = MathX.FloorToInt(z);
        for (int y = World.Layout.MaxY - 1; y >= World.Layout.MinY; y--)
        {
            var cell = new Int3(cx, y, cz);
            if (World.Cell(cell).Material.IsAir) continue;
            return y + (World.ShapeAt(cell).HeightAt(x - cx, z - cz) / 256);
        }

        throw new AssertionException("no land");
    }

    /// <summary>True when the four corners around every corner of the column are joined, so that no wall touches it.</summary>
    public bool IsJoined(double x, double z)
    {
        int cx = MathX.FloorToInt(x), cz = MathX.FloorToInt(z);
        for (int i = 0; i < 4; i++)
        {
            double cornerX = cx + (i & 1), cornerZ = cz + (i >> 1), low = double.MaxValue, high = double.MinValue;
            for (int k = 0; k < 4; k++)
            {
                double top = Top(cornerX + ((k & 1) == 0 ? -1e-9 : 1e-9), cornerZ + ((k >> 1) == 0 ? -1e-9 : 1e-9));
                (low, high) = (Math.Min(low, top), Math.Max(high, top));
            }

            if (high - low > 1e-6) return false;
        }

        return true;
    }

    public void Step(CharacterController body, ref CharacterState state, Double3 move, double dt, bool jump = false) =>
        body.Step(ref state, new CharacterInput(move, jump), dt, Collision, null, _scratch);

    /// <summary>A direction on the ground.</summary>
    public static Double3 Heading(double degrees) => new(DetMath.Cos(degrees * Math.PI / 180), 0, DetMath.Sin(degrees * Math.PI / 180));
}
