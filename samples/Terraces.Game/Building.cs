using System;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;

namespace Terraces;

/// <summary>A kind of building.</summary>
/// <param name="Name">For the player.</param>
/// <param name="Model">
/// Its model in the pak. The model also brings the boxes that bodies and the pointer hit. One of them covers the whole footprint, so the
/// boxes also tell where there is no place for another building.
/// </param>
/// <param name="Width">Columns along X, before it is turned.</param>
/// <param name="Depth">Columns along Z, before it is turned.</param>
public sealed record BuildingKind(string Name, string Model, int Width, int Depth)
{
    /// <summary>Longest side of a footprint.</summary>
    public const int MaxSide = 9;

    private static readonly BuildingKind[] Kinds =
    [
        new("House", "models/house.glb", 7, 5),
        new("Barn", "models/barn.glb", 9, 6),
        new("Stall", "models/stall.glb", 4, 3),
        new("Garden", "models/garden.glb", 5, 4),
    ];

    /// <summary>The order gives the numbers in saved worlds: add new kinds at the end.</summary>
    public static ReadOnlySpan<BuildingKind> All => Kinds;
}

/// <summary>One building, the component of its entity.</summary>
/// <param name="X">Lowest column of the footprint.</param>
/// <param name="Z">Lowest column of the footprint.</param>
/// <param name="Kind">Number in <see cref="BuildingKind.All"/>.</param>
/// <param name="Turns">Quarter turns, 0 to 3. One takes the front from +Z to +X.</param>
/// <param name="Level">Height of the ground under it.</param>
public readonly record struct Building(int X, int Z, int Kind, int Turns, Fixed Level)
{
    public BuildingKind Type => BuildingKind.All[Kind];

    /// <summary>A building with a column in its middle, still without a level.</summary>
    public static Building Around(int kind, int x, int z, int turns)
    {
        var building = new Building(x, z, kind, turns, default);
        return building with { X = x - ((building.Width - 1) / 2), Z = z - ((building.Depth - 1) / 2) };
    }

    /// <summary>Columns along X.</summary>
    public int Width => Turns % 2 == 0 ? Type.Width : Type.Depth;

    /// <summary>Columns along Z.</summary>
    public int Depth => Turns % 2 == 0 ? Type.Depth : Type.Width;

    /// <summary>The middle of the footprint, where the origin of the model is.</summary>
    public Double3 Position => new(X + (Width / 2.0), Level.Metres, Z + (Depth / 2.0));

    public double Yaw => Turns * Math.PI / 2;

    /// <summary>Its number in the save. Footprints do not overlap, so no two buildings have the same lowest column.</summary>
    public ulong Id => (ulong)MathX.Pack(X, Z);

    public static void Write(in Building value, ByteWriter output)
    {
        output.WriteI32(value.X);
        output.WriteI32(value.Z);
        output.WriteU8((byte)value.Kind);
        output.WriteU8((byte)value.Turns);
        output.WriteI32(value.Level.Raw);
    }

    public static Building Read(ref ByteReader input, ushort version)
    {
        var value = new Building(input.ReadI32(), input.ReadI32(), input.ReadU8(), input.ReadU8(), new Fixed(input.ReadI32()));
        if (value.Kind >= BuildingKind.All.Length || value.Turns > 3) throw new WireFormatException("This is no building.");
        return value;
    }
}
