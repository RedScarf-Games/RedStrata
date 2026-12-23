using RedStrata.Core.Mathematics;
using RedStrata.World.Voxels;

namespace RedStrata.World.Fluids;

public sealed partial class FluidSimulator
{
    private static readonly Int3 Up = new(0, 1, 0);

    /// <summary>Applies the flow rules to one cell. Falls first, otherwise spreads sideways toward the nearest drop.</summary>
    private void Process(Int3 cell, long key)
    {
        if (_query.Solid(cell))
        {
            if (_levels.TryGet(key, out _)) _levelChanged?.Invoke(cell);
            _levels.Remove(key);
            return;
        }

        if (_query.IsMissing(cell))
        {
            // Stays noted as waiting, so that the fluid goes on when its content is back.
            if (_levels.TryGet(key, out _)) Schedule(key, ulong.MaxValue);
            return;
        }

        if (!_levels.TryGet(key, out FluidEntry entry))
        {
            if (Open(cell) && _levels.TryGet(FluidCells.Key(cell + Up), out FluidEntry above) && above.Level > 0 && !_query.IsMissing(cell + Up))
                Push(cell, above.Material, FluidLevelMap.SourceLevel - 1);
            return;
        }

        MaterialId mat = entry.Material;
        int level = entry.Level;
        Int3 below = cell + Down;

        if (level < FluidLevelMap.SourceLevel && _rules.Get(mat).InfiniteSources && _query.Solid(below) && SourceNeighbours(cell, mat) >= 2)
        {
            SetLevel(cell, key, mat, FluidLevelMap.SourceLevel);
            return;
        }

        if (level == FluidLevelMap.SourceLevel)
        {
            if (Open(below)) Push(below, mat, FluidLevelMap.SourceLevel - 1);
            else Spread(cell, mat, FluidLevelMap.SourceLevel - 1);
            return;
        }

        if (!Fed(cell, level))
        {
            SetLevel(cell, key, mat, level - 1);
            return;
        }

        if (Open(below)) Push(below, mat, FluidLevelMap.SourceLevel - 1);
        else Spread(cell, mat, level - 1);
    }

    /// <summary>True if fluid above or a horizontal neighbour with a higher level feeds this cell.</summary>
    private bool Fed(Int3 cell, int level)
    {
        if (_levels.TryGet(FluidCells.Key(cell + Up), out FluidEntry above) && above.Level > 0) return true;
        for (int i = 0; i < 4; i++)
        {
            if (_levels.TryGet(FluidCells.Key(cell + Horizontal[i]), out FluidEntry n) && n.Level > level) return true;
        }
        return false;
    }

    private int SourceNeighbours(Int3 cell, MaterialId mat)
    {
        int count = 0;
        for (int i = 0; i < 4; i++)
        {
            if (_levels.TryGet(FluidCells.Key(cell + Horizontal[i]), out FluidEntry n)
                && n.Level == FluidLevelMap.SourceLevel && n.Material == mat)
                count++;
        }
        return count;
    }

    /// <summary>Pushes <paramref name="next"/> into the open horizontal neighbours nearest to a drop (ties: N, E, S, W).</summary>
    private void Spread(Int3 cell, MaterialId mat, int next)
    {
        if (next < 1) return;
        int best = int.MaxValue;
        for (int d = 0; d < 4; d++)
        {
            Int3 nb = cell + Horizontal[d];
            _dirDist[d] = Open(nb) ? DropDistance(nb, _rules.Get(mat).MaxSpread) : int.MaxValue;
            if (_dirDist[d] < best) best = _dirDist[d];
        }
        for (int d = 0; d < 4; d++)
        {
            Int3 nb = cell + Horizontal[d];
            if (!Open(nb)) continue;
            if (best == int.MaxValue || _dirDist[d] == best) Push(nb, mat, next);
        }
    }

    /// <summary>Breadth-first search from an open cell for the nearest open cell with an open cell below it.</summary>
    private int DropDistance(Int3 start, int maxDepth)
    {
        if (Open(start + Down)) return 1;
        int count = 0;
        int head = 0;
        _bfsCell[count] = start;
        _bfsDepth[count] = 1;
        count++;
        while (head < count)
        {
            Int3 c = _bfsCell[head];
            int depth = _bfsDepth[head];
            head++;
            if (depth >= maxDepth) continue;
            for (int i = 0; i < 4; i++)
            {
                Int3 n = c + Horizontal[i];
                if (!Open(n) || Visited(n, count) || count >= _bfsCell.Length) continue;
                if (Open(n + Down)) return depth + 1;
                _bfsCell[count] = n;
                _bfsDepth[count] = depth + 1;
                count++;
            }
        }
        return int.MaxValue;
    }

    private bool Visited(Int3 cell, int count)
    {
        for (int i = 0; i < count; i++)
        {
            if (_bfsCell[i] == cell) return true;
        }
        return false;
    }
}
