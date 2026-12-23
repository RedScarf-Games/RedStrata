using RedStrata.Core.Mathematics;
using RedStrata.World;

namespace RedStrata.World.Generation;

/// <summary>
/// The field compiled from a generation graph. Immutable after construction and safe to sample from many threads:
/// it holds no per-call state, and its only shared structure is the bounded <see cref="SharedCache2D{T}"/>.
/// </summary>
public sealed class GeneratedField : IBaseField
{
    private readonly IColumnStage[] _columns;
    private readonly IMaterialStage[] _materials;
    private readonly IFluidStage[] _fluids;
    private readonly StageContext _context;
    private readonly WorldLayout _layout;

    internal GeneratedField(GeneratorKey key, IColumnStage[] columns, IMaterialStage[] materials, IFluidStage[] fluids, StageContext context)
    {
        Key = key;
        _columns = columns;
        _materials = materials;
        _fluids = fluids;
        _context = context;
        _layout = context.Layout;
        int radius = 0;
        foreach (IColumnStage s in columns) radius = System.Math.Max(radius, s.Radius);
        foreach (IMaterialStage s in materials) radius = System.Math.Max(radius, s.Radius);
        foreach (IFluidStage s in fluids) radius = System.Math.Max(radius, s.Radius);
        MaxRadius = radius;
    }

    public GeneratorKey Key { get; }

    /// <summary>Largest neighbourhood radius declared by any stage.</summary>
    public int MaxRadius { get; }

    public void SampleColumn(int x, int z, ref ColumnSample sample)
    {
        sample.Clear();
        for (int i = 0; i < _columns.Length; i++)
        {
            _columns[i].Apply(x, z, ref sample, _context);
        }
        sample.Surface = ClampToLayout(sample.Surface);
        sample.FluidSurface = ClampToLayout(sample.FluidSurface);
    }

    public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample)
    {
        if (!IsSolidCell(y, in sample)) return MaterialId.Air;
        for (int i = 0; i < _materials.Length; i++)
        {
            if (_materials[i].TryGetMaterial(x, y, z, in sample, _context, out MaterialId id)) return id;
        }
        return MaterialId.Air;
    }

    public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample)
    {
        if (IsSolidCell(y, in sample) || sample.InCavity(y)) return MaterialId.Air;
        int raw = sample.FluidSurface.Raw;
        int floor = raw >> Fixed.Shift;
        bool below = y < floor || (y == floor && (raw & (Fixed.UnitsPerMetre - 1)) != 0);
        if (!below) return MaterialId.Air;
        for (int i = 0; i < _fluids.Length; i++)
        {
            if (_fluids[i].TryGetFluid(x, y, z, in sample, _context, out MaterialId id)) return id;
        }
        return MaterialId.Air;
    }

    /// <summary>A cell is solid when it lies below the surface (a fractional surface cell is solid) and outside cavities.</summary>
    public static bool IsSolidCell(int y, in ColumnSample sample)
    {
        if (sample.InCavity(y)) return false;
        int raw = sample.Surface.Raw;
        int floor = raw >> Fixed.Shift;
        return y < floor || (y == floor && (raw & (Fixed.UnitsPerMetre - 1)) != 0);
    }

    private Fixed ClampToLayout(Fixed value)
    {
        int floor = value.Raw >> Fixed.Shift;
        if (floor < _layout.MinY) return Fixed.FromCells(_layout.MinY);
        if (floor > _layout.MaxY) return Fixed.FromCells(_layout.MaxY);
        return value;
    }
}
