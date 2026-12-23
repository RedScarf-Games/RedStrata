using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;

namespace RedStrata.World.Voxels;

// Rays, collision boxes and the ground of smooth land. Only a world with a smooth material comes here.
public sealed partial class VoxelWorld
{
    /// <summary>A ray that is this close to the surface where it enters a cell, in metres, is on it.</summary>
    private const double OnSurface = 1e-9;

    /// <summary>How far above a point the top of the land around it is looked for, in cells.</summary>
    private const int MaxBuried = 8;

    /// <summary>
    /// The smooth land that a body at a height stands on, or is in: the top of the first thing with collision from there down, or, when
    /// that height is inside of it, the top above, at most 8 m higher. False when there is none, or its top is not smooth land. Blocks and
    /// stepped land are only in <see cref="CollectCollisionBoxes"/>.
    /// </summary>
    /// <param name="x">Column.</param>
    /// <param name="z">Column.</param>
    /// <param name="y">Height to begin at.</param>
    /// <param name="down">How far below it to look, in metres.</param>
    /// <param name="cell">The cell that has the top.</param>
    /// <param name="shape">Its corners; they can lie above and below the cell.</param>
    public bool TryGetGround(int x, int z, double y, double down, out Int3 cell, out LandShape shape)
    {
        cell = default;
        shape = default;
        if (!_materials.HasSmooth || !(y >= _layout.MinY - 1) || !(down >= 0)) return false;
        int at = y >= _layout.MaxY ? _layout.MaxY - 1 : MathX.FloorToInt(y);
        int lowest = Math.Max(_layout.MinY, MathX.FloorToInt(Math.Max(y - down, _layout.MinY)));
        CellInfo info = Cell(new Int3(x, at, z));
        if (Collides(in info))
        {
            int highest = at + MaxBuried;
            while (true)
            {
                CellInfo above = Cell(new Int3(x, at + 1, z));
                if (!Collides(in above) || (info.Fill != 0 && !IsSmooth(in above))) break;
                if (++at > highest) return false;
                info = above;
            }
        }
        else
        {
            // One cell further, because a top can rise into the cell above its own.
            do
            {
                if (--at < lowest - 1 || at < _layout.MinY) return false;
                info = Cell(new Int3(x, at, z));
            }
            while (!Collides(in info));
        }

        if (info.ObjectId != 0 || !IsSmooth(in info)) return false;
        LandShape found = ShapeAt(new Int3(x, at, z));
        if (at < lowest && at + (Highest(in found) / (double)SmoothLand.Unit) < y - down) return false;
        cell = new Int3(x, at, z);
        shape = found;
        return true;
    }

    private bool Collides(in CellInfo info) => info.ObjectId != 0 || _materials.HasCollision(info.Material);

    private bool IsSmooth(in CellInfo info) => info.Block.IsNone && _materials.IsSmooth(info.Material);

    private static int Lowest(in LandShape shape) => Math.Min(Math.Min(shape.H00, shape.H10), Math.Min(shape.H01, shape.H11));

    private static int Highest(in LandShape shape) => Math.Max(Math.Max(shape.H00, shape.H10), Math.Max(shape.H01, shape.H11));

    /// <summary>As <see cref="CollectCollisionBoxes"/>, with a smooth top ending at its lowest corner.</summary>
    private void CollectSmoothBoxes(in Aabb box, List<Aabb> output, Int3 first, Int3 last)
    {
        for (int x = first.X; x <= last.X; x++)
        {
            for (int z = first.Z; z <= last.Z; z++)
            {
                bool open = false;
                double runBottom = 0;
                double runTop = 0;
                CellInfo above = Cell(new Int3(x, first.Y, z));
                for (int y = first.Y; y <= last.Y; y++)
                {
                    CellInfo info = above;
                    above = Cell(new Int3(x, y + 1, z));
                    if (!Collides(in info))
                    {
                        FlushRun(in box, output, x, z, open, runBottom, runTop);
                        open = false;
                        continue;
                    }

                    double top;
                    if (info.ObjectId != 0 || !IsSmooth(in info))
                    {
                        top = info.Fill == 0 || info.ObjectId != 0 ? y + 1.0 : y + (info.Fill / (double)SmoothLand.Unit);
                    }
                    else if (!IsSmooth(in above))
                    {
                        top = y + (Lowest(ShapeAt(new Int3(x, y, z))) / (double)SmoothLand.Unit); // below the floor of the cell it shortens the run
                    }
                    else
                    {
                        top = y + 1.0;
                        if (y == last.Y && above.ObjectId == 0 && above.Fill != 0)
                        {
                            top += Math.Min(0, Lowest(ShapeAt(new Int3(x, y + 1, z)))) / (double)SmoothLand.Unit;
                        }
                    }

                    if (!open || runTop != y)
                    {
                        FlushRun(in box, output, x, z, open, runBottom, runTop);
                        open = true;
                        runBottom = y;
                    }

                    runTop = top;
                }

                FlushRun(in box, output, x, z, open, runBottom, runTop);
            }
        }
    }

    /// <summary>
    /// As <see cref="Hits"/>. Land is solid from below up to the triangles of its top, which can go through the cell above and below the one
    /// that has it.
    /// </summary>
    private bool HitsSmooth(in CellInfo info, Int3 cell, MaterialFlags mask, in Double3 origin, in Double3 direction, double entry, double exit,
        double maxDistance, Int3 normal, out RaycastHit hit)
    {
        bool inside = info.ObjectId == 0 && IsSmooth(in info);
        Int3 top = cell;
        CellInfo owner = info;
        if (inside)
        {
            CellInfo above = Cell(cell + Int3.UnitY);
            if (IsSmooth(in above))
            {
                top = cell + Int3.UnitY;
                if (above.Fill == 0) return Hits(info with { Fill = 0 }, cell, mask, in origin, in direction, entry, exit, maxDistance, normal, out hit);
            }
        }
        else
        {
            top = cell - Int3.UnitY;
            if (info.ObjectId == 0 && SmoothCell.Of(in info, _materials).IsOpen) owner = Cell(top);
            if (!IsSmooth(in owner) || owner.ObjectId != 0) return HitsOther(in info, in origin, in direction, out hit);
        }

        if ((_materials.Material(owner.Material).Flags & mask) == MaterialFlags.None) return HitsOther(in info, in origin, in direction, out hit);
        LandShape shape = ShapeAt(top);
        if (!inside && Highest(in shape) <= SmoothLand.Unit) return HitsOther(in info, in origin, in direction, out hit);
        if (inside && top != cell && Lowest(in shape) >= 0)
        {
            return Hits(info with { Fill = 0 }, cell, mask, in origin, in direction, entry, exit, maxDistance, normal, out hit);
        }

        double start = Above(in shape, top, in origin, in direction, entry);
        if (start < -OnSurface)
        {
            hit = new RaycastHit(true, inside ? cell : top, normal, origin + (direction * entry), entry, owner.Material);
            return true;
        }

        // The rest of the cell: fluid, a plant.
        if (HitsOther(inside ? info with { Material = MaterialId.Air } : info, in origin, in direction, out hit)) return true;

        // The height above each triangle is linear along the ray, so its ends in the triangle say all.
        double end = Math.Min(exit, maxDistance);
        bool low = shape.SplitsFromLowCorner;
        double rate = low ? direction.X - direction.Z : direction.X + direction.Z;
        double offset = low ? origin.X - top.X - (origin.Z - top.Z) : origin.X - top.X + (origin.Z - top.Z) - 1;
        double middle = rate == 0 ? end : Math.Clamp(-offset / rate, entry, Math.Max(entry, end));
        double from = entry, to = middle;
        for (int part = 0; part < 2; part++)
        {
            double finish = Above(in shape, top, in origin, in direction, to);
            if (to > from && finish <= 0 && (finish < start || start <= OnSurface))
            {
                double at = start <= 0 ? from : from + ((to - from) * (start / (start - finish)));
                (int riseX, int riseZ) = Rise(in shape, top, origin + (direction * ((from + to) / 2)));
                if ((direction.Y * SmoothLand.Unit) - (direction.X * riseX) - (direction.Z * riseZ) < 0)
                {
                    hit = new RaycastHit(true, top, new Int3(0, 1, 0), origin + (direction * at), at, owner.Material) { RiseX = (short)riseX, RiseZ = (short)riseZ };
                    return true;
                }
            }

            (from, start) = (to, finish);
            to = Math.Max(middle, end);
        }

        hit = RaycastHit.Miss;
        return false;

        // What is not land: fluid, an object, a block, something with no flag of the land.
        bool HitsOther(in CellInfo content, in Double3 origin, in Double3 direction, out RaycastHit other)
        {
            other = RaycastHit.Miss;
            if (content.Material.IsAir && content.Fluid.IsAir && content.ObjectId == 0) return false;
            return Hits(in content, cell, mask, in origin, in direction, entry, exit, maxDistance, normal, out other);
        }
    }

    /// <summary>Height of a point of a ray above the top of a cell, in metres.</summary>
    private static double Above(in LandShape shape, Int3 top, in Double3 origin, in Double3 direction, double at)
    {
        double x = Math.Clamp(origin.X + (direction.X * at) - top.X, 0, 1);
        double z = Math.Clamp(origin.Z + (direction.Z * at) - top.Z, 0, 1);
        return origin.Y + (direction.Y * at) - top.Y - (shape.HeightAt(x, z) / SmoothLand.Unit);
    }

    /// <summary>How much the triangle at a point rises along x and z.</summary>
    private static (int X, int Z) Rise(in LandShape shape, Int3 top, Double3 point)
    {
        double x = point.X - top.X, z = point.Z - top.Z;
        if (shape.SplitsFromLowCorner)
        {
            return x >= z ? (shape.H10 - shape.H00, shape.H11 - shape.H10) : (shape.H11 - shape.H01, shape.H01 - shape.H00);
        }

        return x + z <= 1 ? (shape.H10 - shape.H00, shape.H01 - shape.H00) : (shape.H11 - shape.H01, shape.H11 - shape.H10);
    }
}
