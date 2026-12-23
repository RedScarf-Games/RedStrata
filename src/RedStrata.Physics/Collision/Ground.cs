using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;

namespace RedStrata.Physics.Collision;

/// <summary>
/// The land around one body where it slopes. A body stands on a slope with the middle of its feet, so for a given middle this turns the
/// tops into boxes that the normal sweep understands:
/// <list type="bullet">
/// <item>The column under the middle ends at the height of its top there.</item>
/// <item>A column beside it whose top goes on from there without a step is no obstacle, though it may be higher.</item>
/// <item>A column with a step at the common border is a ledge or a wall, as high as at its nearest point.</item>
/// <item>Blocks, objects and stepped land stay as they are.</item>
/// </list>
/// </summary>
internal ref struct Ground
{
    /// <summary>Widest body that stands on slopes. A wider one meets the boxes only, or one step would need hundreds of columns.</summary>
    public const double MaxWidth = 4;

    /// <summary>Columns along one axis that a region of <see cref="MaxWidth"/> and 1 m of way can touch.</summary>
    private const int MaxSide = 7;

    /// <summary>Tops for the caller to put on its stack.</summary>
    public const int MaxTops = MaxSide * MaxSide;

    /// <summary>Two heights closer than this are the same. Corners are multiples of 1/256 m.</summary>
    private const double Same = 1e-6;

    /// <summary>A column that is no obstacle ends this far below the feet.</summary>
    private const double Below = 0.01;

    private readonly ICollisionSource _source;
    private readonly List<Aabb> _boxes;
    private readonly Span<Slot> _slots;
    private int _x, _z, _sizeX, _sizeZ;
    private int _collected;

    internal struct Slot
    {
        public GroundTop Top;
        public double Height;
        public bool Exists;
        public bool Done;
    }

    /// <param name="source">World collision.</param>
    /// <param name="boxes">Reused list. The boxes of the region come first, those for the last middle after them.</param>
    /// <param name="slots">Room for <see cref="MaxTops"/> columns.</param>
    public Ground(ICollisionSource source, List<Aabb> boxes, Span<Slot> slots)
    {
        _source = source;
        _boxes = boxes;
        _slots = slots;
    }

    /// <summary>The boxes for the middle of the last <see cref="Build"/>.</summary>
    public readonly ReadOnlySpan<Aabb> Obstacles => CollectionsMarshal.AsSpan(_boxes)[_collected..];

    /// <summary>Reads the land in a region. False when no top in it slopes, so that the boxes alone are exact.</summary>
    /// <param name="region">All that the body can touch.</param>
    /// <param name="feet">Height of the feet. The top of each column is looked for from there.</param>
    public bool Gather(in Aabb region, double feet)
    {
        _boxes.Clear();
        _source.CollectBoxes(in region, _boxes);
        _collected = _boxes.Count;
        region.CellRange(out Int3 first, out Int3 last);
        (_x, _z) = (first.X, first.Z);
        (_sizeX, _sizeZ) = (Math.Min(last.X - first.X + 1, MaxSide), Math.Min(last.Z - first.Z + 1, MaxSide));
        double down = Math.Max(0, feet - region.Min.Y);
        bool slopes = false;
        for (int i = 0; i < _sizeX * _sizeZ; i++)
        {
            ref Slot slot = ref _slots[i];
            slot.Exists = _source.TryGround(_x + (i % _sizeX), _z + (i / _sizeX), feet, down, out slot.Top);
            slopes |= slot.Exists && !slot.Top.IsFlat;
        }

        return slopes;
    }

    /// <summary>Makes <see cref="Obstacles"/> for a body with its middle at a point.</summary>
    /// <param name="x">Middle.</param>
    /// <param name="z">Middle.</param>
    /// <param name="height">Height of the land under the middle.</param>
    /// <param name="ledges">False leaves out the ledges.</param>
    /// <returns>True when smooth land is under the middle.</returns>
    public bool Build(double x, double z, out double height, bool ledges = true)
    {
        int middleX = MathX.FloorToInt(x), middleZ = MathX.FloorToInt(z);
        bool stands = TryTop(middleX, middleZ, out GroundTop under);
        height = stands ? under.HeightAt(x, z) : double.NegativeInfinity;
        for (int i = 0; i < _sizeX * _sizeZ; i++)
        {
            ref Slot slot = ref _slots[i];
            if (!slot.Exists) continue;
            slot.Done = false;
            int sideX = Math.Sign(slot.Top.X - middleX), sideZ = Math.Sign(slot.Top.Z - middleZ);
            if (sideX == 0 && sideZ == 0)
            {
                slot.Height = height;
                continue;
            }

            slot.Height = ledges ? slot.Top.HeightAt(x, z) : double.NegativeInfinity;
            if (ledges && TryTop(slot.Top.X - sideX, slot.Top.Z - sideZ, out GroundTop before))
            {
                double nearX = Math.Clamp(x, slot.Top.X, slot.Top.X + 1), nearZ = Math.Clamp(z, slot.Top.Z, slot.Top.Z + 1);
                double border = before.HeightAt(nearX, nearZ);
                if (slot.Height <= border + Same) slot.Height = Math.Min(slot.Top.Lowest, (stands ? height : border) - Below);
            }
        }

        if (_boxes.Count > _collected) _boxes.RemoveRange(_collected, _boxes.Count - _collected);
        for (int i = 0; i < _collected; i++)
        {
            Aabb box = _boxes[i];
            int column = SlotOf(in box);
            if (column >= 0)
            {
                ref Slot slot = ref _slots[column];
                slot.Done = true;
                if (slot.Height <= box.Min.Y) continue;
                box = new Aabb(box.Min, box.Max.WithY(slot.Height));
            }

            _boxes.Add(box);
        }

        // The box ended below the region, or had no height.
        for (int i = 0; i < _sizeX * _sizeZ; i++)
        {
            ref Slot slot = ref _slots[i];
            if (!slot.Exists || slot.Done || slot.Height <= slot.Top.Lowest) continue;
            _boxes.Add(new Aabb(new Double3(slot.Top.X, slot.Top.Lowest - 1, slot.Top.Z), new Double3(slot.Top.X + 1, slot.Height, slot.Top.Z + 1)));
        }

        return stands;
    }

    /// <summary>The top of a column of the region.</summary>
    public readonly bool TryTop(int x, int z, out GroundTop top)
    {
        top = default;
        if ((uint)(x - _x) >= (uint)_sizeX || (uint)(z - _z) >= (uint)_sizeZ) return false;
        ref Slot slot = ref _slots[x - _x + ((z - _z) * _sizeX)];
        top = slot.Top;
        return slot.Exists;
    }

    /// <summary>The column that a collected box belongs to, if it ends at the lowest corner of its top, else -1.</summary>
    private readonly int SlotOf(in Aabb box)
    {
        double x = box.Min.X - _x, z = box.Min.Z - _z;
        if (!(x >= 0 && x < _sizeX && z >= 0 && z < _sizeZ) || box.Max.X - box.Min.X != 1 || box.Max.Z - box.Min.Z != 1) return -1;
        int column = (int)x + ((int)z * _sizeX);
        ref Slot slot = ref _slots[column];
        return slot.Exists && !slot.Done && slot.Top.X == box.Min.X && slot.Top.Z == box.Min.Z && slot.Top.Lowest == box.Max.Y ? column : -1;
    }
}
