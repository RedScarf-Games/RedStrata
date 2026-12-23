using System;
using System.Numerics;
using RedStrata.World;

namespace RedStrata.View;

/// <content>Which tiles are wanted and shown, and what the near land takes out of them.</content>
internal sealed partial class FarTiles
{
    private static readonly Comparison<FarTile> MostUrgentFirst = static (a, b) => a.Missing != b.Missing ? (a.Missing ? -1 : 1) : a.Distance.CompareTo(b.Distance);

    private void Select()
    {
        _selection++;
        _complete = false;
        _wanted.Clear();
        ForRoots(static (tiles, x, z) => tiles.Want(tiles._topLevel, x, z));
        foreach (FarTile tile in _wanted)
        {
            tile.Missing = !IsFull(tile.Level, tile.X, tile.Z) && !IsBelowTile(tile);
        }

        _wanted.Sort(MostUrgentFirst);
    }

    private void ForRoots(Action<FarTiles, int, int> action)
    {
        int size = FarTile.SizeOf(_topLevel);
        double radius = _options.Radius;
        int x0 = ToTile((long)Math.Floor(_anchor.X - radius), size), x1 = ToTile((long)Math.Floor(_anchor.X + radius), size);
        int z0 = ToTile((long)Math.Floor(_anchor.Z - radius), size), z1 = ToTile((long)Math.Floor(_anchor.Z + radius), size);
        for (int z = z0; z <= z1; z++)
        {
            for (int x = x0; x <= x1; x++)
            {
                action(this, x, z);
            }
        }
    }

    private void Want(int level, int x, int z)
    {
        double distance = DistanceSquared(level, x, z);
        if (distance > _options.Radius * _options.Radius)
        {
            return;
        }

        if (IsSplit(level, distance))
        {
            for (int i = 0; i < 4; i++)
            {
                Want(level - 1, (2 * x) + (i & 1), (2 * z) + (i >> 1));
            }

            return;
        }

        ref FarTile? slot = ref _tiles.GetValueRefOrAddDefault(Key(level, x, z), out bool existed)!;
        if (!existed)
        {
            slot = new FarTile(level, x, z) { Index = _all.Count };
            _all.Add(slot);
        }

        (slot!.Wanted, slot.Distance) = (_selection, distance);
        _wanted.Add(slot);
    }

    /// <summary>Under the near land the tiles are not finer than at its edge.</summary>
    private bool IsSplit(int level, double distanceSquared)
    {
        double size = _options.Detail * FarTile.SizeOf(level), covered = _nearRadius * WorldLayout.ChunkSize;
        return level > 0 && distanceSquared < size * size && covered < size;
    }

    private double DistanceSquared(int level, int x, int z)
    {
        double size = FarTile.SizeOf(level);
        double dx = Math.Max(0, Math.Max((x * size) - _anchor.X, _anchor.X - ((x + 1) * size)));
        double dz = Math.Max(0, Math.Max((z * size) - _anchor.Z, _anchor.Z - ((z + 1) * size)));
        return (dx * dx) + (dz * dz);
    }

    /// <summary>Lists the tiles to show and drops those that are neither shown nor wanted.</summary>
    private void Arrange()
    {
        _arrangement++;
        _shown.Clear();
        ForRoots(static (tiles, x, z) => tiles.Show(tiles._topLevel, x, z));
        for (int i = _all.Count - 1; i >= 0; i--)
        {
            FarTile tile = _all[i];
            if (tile.Wanted != _selection && tile.Drawn != _arrangement)
            {
                Drop(tile);
            }
        }
    }

    /// <summary>
    /// Covers a place as well as it can be. A place that <see cref="IsFull"/> calls full is covered without a hole, and no place twice.
    /// </summary>
    private void Show(int level, int x, int z)
    {
        FarTile? tile = ReadyTile(level, x, z);
        bool below = _readyBelow.ContainsKey(Key(level, x, z));
        double distance = DistanceSquared(level, x, z);
        if ((tile is null && !below) || distance > _options.Radius * _options.Radius)
        {
            return;
        }

        if (tile is not null && !(IsSplit(level, distance) && below && AreChildrenFull(level, x, z)))
        {
            tile.Drawn = _arrangement;
            _shown.Add(tile);
            return;
        }

        for (int i = 0; i < 4; i++)
        {
            Show(level - 1, (2 * x) + (i & 1), (2 * z) + (i >> 1));
        }
    }

    private bool AreChildrenFull(int level, int x, int z)
    {
        for (int i = 0; i < 4; i++)
        {
            if (!IsFull(level - 1, (2 * x) + (i & 1), (2 * z) + (i >> 1)))
            {
                return false;
            }
        }

        return true;
    }

    private bool IsFull(int level, int x, int z) => ReadyTile(level, x, z) is not null
        || DistanceSquared(level, x, z) > _options.Radius * _options.Radius
        || (_readyBelow.ContainsKey(Key(level, x, z)) && AreChildrenFull(level, x, z));

    /// <summary>A coarser tile covers the place.</summary>
    private bool IsBelowTile(FarTile tile)
    {
        for (int level = tile.Level + 1, up = 1; level <= _topLevel; level++, up++)
        {
            if (ReadyTile(level, tile.X >> up, tile.Z >> up) is not null)
            {
                return true;
            }
        }

        return false;
    }

    private FarTile? ReadyTile(int level, int x, int z) => _tiles.TryGetValue(Key(level, x, z), out FarTile? tile) && tile.Ready ? tile : null;

    /// <summary>For all places that contain the tile.</summary>
    private void CountReady(FarTile tile, int change)
    {
        for (int level = tile.Level + 1, up = 1; level <= _topLevel; level++, up++)
        {
            long key = Key(level, tile.X >> up, tile.Z >> up);
            ref int count = ref _readyBelow.GetValueRefOrAddDefault(key, out _);
            count += change;
            if (count == 0)
            {
                _readyBelow.Remove(key);
            }
        }
    }

    private void Drop(FarTile tile)
    {
        _tiles.Remove(Key(tile.Level, tile.X, tile.Z));
        FarTile last = _all[^1];
        _all[tile.Index] = last;
        last.Index = tile.Index;
        _all.RemoveAt(_all.Count - 1);
        if (tile.Ready)
        {
            CountReady(tile, -1);
        }

        MeshBytes -= tile.Bytes;
        if (tile.Samples is not null && tile.Job?.Samples != tile.Samples)
        {
            _spareSamples.Push(tile.Samples); // otherwise the worker still reads them
        }

        tile.Job?.Cancel();
        if (tile.Mesh is null)
        {
            return;
        }

        if (_spareMeshes.Count < MaxSpareMeshes)
        {
            _spareMeshes.Push(tile.Mesh);
        }
        else
        {
            tile.Mesh.Dispose();
        }
    }

    /// <summary>Finds the meshes that do not fit the near land any more.</summary>
    private void CompareCuts()
    {
        foreach (FarTile tile in _all)
        {
            if (tile.Ready)
            {
                CompareCut(tile);
            }
        }
    }

    private void CompareCut(FarTile tile)
    {
        tile.Recut = CutState.Current;
        if ((!FindCut(tile, _cut) && !tile.HasCut) || _cut.AsSpan().SequenceEqual(tile.Cut))
        {
            return;
        }

        // Where the mesh leaves out more than it should.
        tile.Recut = CutState.Later;
        for (int v = 0; v < tile.Cells; v++)
        {
            uint more = tile.Cut[v] & ~_cut[v];
            if (more != 0)
            {
                tile.Recut = CutState.Soon;
                if (!AreShown(tile, v, more))
                {
                    tile.Recut = CutState.Now;
                    break;
                }
            }
        }

        _complete = false;
    }

    /// <summary>The near land is in all cells of a row that have a bit.</summary>
    private bool AreShown(FarTile tile, int v, uint cells)
    {
        int chunks = tile.Size / WorldLayout.ChunkSize / tile.Cells;
        for (; cells != 0; cells &= cells - 1)
        {
            if (!IsShown(tile, BitOperations.TrailingZeroCount(cells), v, chunks))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>What a mesh made now has to leave out.</summary>
    /// <returns>False if that is nothing.</returns>
    private bool FindCut(FarTile tile, uint[] cut)
    {
        Array.Clear(cut);
        int radius = _near.LastingRadius;
        (int cx, int cz) = _near.CoverCenter;
        int cells = tile.Cells, chunks = tile.Size / WorldLayout.ChunkSize / cells;
        long x0 = (long)tile.X * cells * chunks, z0 = (long)tile.Z * cells * chunks;

        // Cells of the tile that are completely in the square of the near land.
        int u0 = First(cx - (long)radius - x0), u1 = Last(cx + (long)radius - x0);
        int v0 = First(cz - (long)radius - z0), v1 = Last(cz + (long)radius - z0);
        bool any = false;
        for (int v = v0; v <= v1; v++)
        {
            for (int u = u0; u <= u1; u++)
            {
                if (IsShown(tile, u, v, chunks))
                {
                    cut[v] |= 1u << u;
                    any = true;
                }
            }
        }

        return any;

        int First(long chunk) => (int)Math.Clamp(-FloorDiv(-chunk, chunks), 0, cells);
        int Last(long chunk) => (int)Math.Clamp(FloorDiv(chunk + 1, chunks) - 1, -1, cells - 1);
    }

    private bool IsShown(FarTile tile, int u, int v, int chunks)
    {
        int x0 = ((tile.X * tile.Cells) + u) * chunks, z0 = ((tile.Z * tile.Cells) + v) * chunks;
        for (int i = 0; i < chunks * chunks; i++)
        {
            if (!_near.IsShown(x0 + (i % chunks), z0 + (i / chunks)))
            {
                return false;
            }
        }

        return true;
    }
}
