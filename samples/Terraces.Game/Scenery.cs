using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Render.GL;
using RedStrata.World.Generation;

namespace Terraces;

/// <summary>
/// Trees and stones. Nothing of them is saved: their places follow from the seed, and they stand on the ground as it is now, but not on roads
/// and beside buildings.
/// </summary>
public sealed class Scenery
{
    private readonly IVillage _village;
    private readonly FeatureGrid _places = new(cellSize: 8, salt: 0x7EEE, probability: 0.55);
    private readonly List<MeshInstance> _trees = [], _stones = [];
    private (Int3 Middle, int Radius, int Version) _made;

    public Scenery(IVillage village) => _village = village;

    public ReadOnlySpan<MeshInstance> Trees => CollectionsMarshal.AsSpan(_trees);
    public ReadOnlySpan<MeshInstance> Stones => CollectionsMarshal.AsSpan(_stones);

    /// <summary>Call it once per frame. It works only after the land has changed or the focus has moved on.</summary>
    /// <param name="focus">Middle of what is shown.</param>
    /// <param name="radius">Metres around it.</param>
    public void Update(Double3 focus, int radius)
    {
        const int step = 16;
        var middle = new Int3(MathX.FloorDiv((int)Math.Floor(focus.X), step) * step, 0, MathX.FloorDiv((int)Math.Floor(focus.Z), step) * step);
        if (_made == (middle, radius, _village.Version)) return;
        _made = (middle, radius, _village.Version);
        _trees.Clear();
        _stones.Clear();
        for (int z = _places.CellOf(middle.Z - radius); z <= _places.CellOf(middle.Z + radius); z++)
        {
            for (int x = _places.CellOf(middle.X - radius); x <= _places.CellOf(middle.X + radius); x++)
            {
                if (_places.TryGetFeature(x, z, out Feature place)) Add(place);
            }
        }
    }

    private void Add(Feature place)
    {
        (int x, int z) = (place.X, place.Z);

        // Woods and clearings.
        bool tree = Noise.Fbm2(seed: 21, x / 60.0, z / 60.0, octaves: 2) > Hash64.ToSigned(Hash64.Mix(place.Seed, 1)) * 0.25;
        if (!tree && Hash64.Below(Hash64.Mix(place.Seed, 2), 5) != 0) return;
        if (!_village.IsLoaded(x, z) || _village.Land.Roads[x, z] || !_village.Buildings.IsFree(x - 2, z - 2, 5, 5)
            || Heights.At(_village.Voxels, x + 0.5, z + 0.5) is not { } ground)
        {
            return;
        }

        double size = 0.75 + (0.6 * Hash64.ToUnit(Hash64.Mix(place.Seed, 3)));
        uint shade = 215 + (uint)Hash64.Below(Hash64.Mix(place.Seed, 4), 41);
        (tree ? _trees : _stones).Add(new MeshInstance(new Double3(x + 0.5, ground, z + 0.5), Hash64.ToUnit(Hash64.Mix(place.Seed, 5)) * Math.Tau,
            size, Tint: (shade << 16) | (255 << 8) | (shade - 20)));
    }
}
