using System;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.World;

namespace Terraces;

/// <summary>What the pointer does to the land.</summary>
public enum Tool
{
    Dig,
    Raise,
    Road,
    Build,
    Water,
    Remove,
}

/// <summary>The square of columns under the pointer.</summary>
/// <param name="X">Lowest column.</param>
/// <param name="Z">Lowest column.</param>
/// <param name="Size">Columns per side.</param>
public readonly record struct Brush(int X, int Z, int Size)
{
    public const int MaxSize = 16;

    /// <summary>The brush with a column in its middle.</summary>
    public static Brush Around(int x, int z, int size) => new(x - ((size - 1) / 2), z - ((size - 1) / 2), size);
}

/// <summary>
/// The rules of the tools that work with a brush. A stroke that digs or raises has one level: the first half metre below or above the ground
/// where it began. It cuts or fills every column it touches to that level and leaves the ones that are beyond it already, so a long stroke
/// makes a terrace. Other strokes make a road on dry land, or remove roads, springs and drains. The land under a building stays as it is.
/// </summary>
public sealed class Earthworks(GameWorld world, History history, Buildings buildings, Water water, MaterialId fill)
{
    private const int HalfMetre = Fixed.UnitsPerMetre / 2;
    private Tool _tool;
    private int _size, _x, _z;

    /// <summary>A stroke is going on.</summary>
    public bool Working { get; private set; }

    /// <summary>Height that the stroke brings the land to.</summary>
    public Fixed Level { get; private set; }

    /// <summary>Level of a stroke that begins on ground of this height.</summary>
    public static Fixed LevelFor(Tool tool, Fixed ground)
    {
        if (tool is not (Tool.Dig or Tool.Raise)) return ground;
        int steps = tool == Tool.Dig ? MathX.FloorDiv(ground.Raw - 1, HalfMetre) : MathX.FloorDiv(ground.Raw, HalfMetre) + 1;
        return Fixed.Min(Fixed.Max(new Fixed(steps * HalfMetre), Fixed.FromCells(Land.Layout.MinY + 1)), Fixed.FromCells(Land.Layout.MaxY));
    }

    /// <summary>Begins a stroke and works on the columns around this one. Land that is not loaded or cannot be changed stays as it is.</summary>
    public void Begin(Tool tool, int x, int z, int size)
    {
        End();
        if (!world.Voxels.TryGetSurface(x, z, out Fixed ground, out _)) return;
        (_tool, _size, _x, _z) = (tool, size, x, z);
        Level = LevelFor(tool, ground);
        Working = true;
        history.Begin();
        Apply(Brush.Around(x, z, size));
    }

    /// <summary>Goes on with the stroke. It works on the whole way to this column, because a fast pointer skips columns.</summary>
    public void MoveTo(int x, int z)
    {
        if (!Working) return;
        (int fromX, int fromZ) = (_x, _z);
        int steps = Math.Max(Math.Abs(x - fromX), Math.Abs(z - fromZ));
        for (int i = 1; i <= steps; i++)
        {
            double part = i / (double)steps;
            Apply(Brush.Around((int)Math.Round(MathX.Lerp(fromX, x, part)), (int)Math.Round(MathX.Lerp(fromZ, z, part)), _size));
        }

        (_x, _z) = (x, z);
    }

    private void Apply(Brush brush)
    {
        for (int z = brush.Z; z < brush.Z + brush.Size; z++)
        {
            for (int x = brush.X; x < brush.X + brush.Size; x++)
            {
                if (world.CanEdit(new Int3(x, 0, z)) && buildings.IsFree(x, z, 1, 1)) Work(x, z);
            }
        }
    }

    /// <summary>Puts a spring or a drain on a column, but not under a building.</summary>
    public void Place(Source source, int x, int z)
    {
        if (!world.CanEdit(new Int3(x, 0, z)) || !buildings.IsFree(x, z, 1, 1)) return;
        history.Begin();
        history.SetSource(x, z, source);
        history.End();
    }

    /// <summary>Ends the stroke.</summary>
    public void End()
    {
        if (!Working) return;
        Working = false;
        history.End();
    }

    private void Work(int x, int z)
    {
        if (_tool == Tool.Road)
        {
            if (water.DepthAt(x, z) < Water.Visible) history.SetRoad(x, z, true);
        }
        else if (_tool == Tool.Remove)
        {
            history.SetRoad(x, z, false);
            history.SetSource(x, z, Source.None);
        }
        else if (world.Voxels.TryGetSurface(x, z, out Fixed ground, out _) && (_tool == Tool.Dig ? ground > Level : ground < Level))
        {
            history.SetSurface(x, z, Level, fill);
        }
    }
}
