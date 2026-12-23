using System;
using RedStrata.World;

namespace RedStrata.World.Generation;

/// <summary>
/// Mutates the natural column at (x, z). Stages run in dependency order. Each stage sees the results of the
/// stages it lists in <see cref="Requires"/> through the fields of the column sample passed to <c>Apply</c>.
/// Stages must be stateless (or hold only immutable, pre-computed data).
/// </summary>
public interface IColumnStage
{
    string Name { get; }
    /// <summary>Horizontal neighbourhood (in cells) this stage reads around (x, z).</summary>
    int Radius { get; }
    /// <summary>Names of column stages that must run before this one. Null is treated as empty.</summary>
    string[] Requires { get; }
    void Apply(int x, int z, ref ColumnSample sample, StageContext context);
}

/// <summary>Decides the solid material of an empty-or-solid cell. The first stage returning true wins.</summary>
public interface IMaterialStage
{
    string Name { get; }
    int Radius { get; }
    bool TryGetMaterial(int x, int y, int z, in ColumnSample sample, StageContext context, out MaterialId material);
}

/// <summary>Decides the fluid of a non-solid cell below the fluid surface. The first stage returning true wins.</summary>
public interface IFluidStage
{
    string Name { get; }
    int Radius { get; }
    bool TryGetFluid(int x, int y, int z, in ColumnSample sample, StageContext context, out MaterialId fluid);
}

/// <summary>
/// Per-field, read-only inputs shared by all stages: the seed, the layout, the material registry and a bounded,
/// thread-safe cache for expensive 2D features owned by the field instance.
/// </summary>
public sealed class StageContext
{
    public StageContext(ulong seed, WorldLayout layout, MaterialRegistry materials, SharedCache2D<double> features)
    {
        ArgumentNullException.ThrowIfNull(materials);
        ArgumentNullException.ThrowIfNull(features);
        Seed = seed;
        Layout = layout;
        Materials = materials;
        Features = features;
    }

    public ulong Seed { get; }
    public WorldLayout Layout { get; }
    public MaterialRegistry Materials { get; }
    public SharedCache2D<double> Features { get; }
}
