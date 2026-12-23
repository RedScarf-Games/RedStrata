using System;
using RedStrata.World;

namespace RedStrata.Gameplay;

/// <summary>
/// The blocks of a game: a material registry plus one colour per material. Add blocks at startup in a fixed order,
/// because saves store ids and ids follow that order. Opening a world freezes the set.
/// </summary>
public sealed class BlockSet
{
    /// <summary>Flags of an ordinary full block.</summary>
    public const MaterialFlags Cube = MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision;

    private int[] _colors = new int[16];

    /// <summary>The registry to pass to <see cref="GameWorldOptions"/>.</summary>
    public MaterialRegistry Registry { get; } = new();

    /// <summary>Colour of each material as 0xRRGGBB, indexed by <see cref="MaterialId.Value"/>. Entry 0 is air.</summary>
    public ReadOnlySpan<int> Colors
    {
        get
        {
            Reserve(Registry.MaterialCount); // materials registered directly have colour 0
            return _colors.AsSpan(0, Registry.MaterialCount);
        }
    }

    /// <summary>Adds a block and returns its material.</summary>
    /// <param name="key">Unique content key, for example <c>game:stone</c>.</param>
    /// <param name="color">Colour as 0xRRGGBB.</param>
    /// <param name="flags">Behaviour of the block.</param>
    /// <exception cref="InvalidOperationException">A world is already open with this set.</exception>
    public MaterialId Add(string key, int color, MaterialFlags flags = Cube)
    {
        MaterialId id = Registry.RegisterMaterial(key, flags);
        Reserve(id.Value + 1);
        _colors[id.Value] = color;
        return id;
    }

    private void Reserve(int count)
    {
        if (count > _colors.Length)
        {
            Array.Resize(ref _colors, Math.Max(count, _colors.Length * 2));
        }
    }
}
