using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Hosting;
using RedStrata.Physics;
using RedStrata.Physics.Collision;
using RedStrata.World;

namespace RedStrata.Gameplay;

/// <summary>
/// Collision of a hosted world in which every column that is not loaded is a wall. The normal sweep then stops a body at the
/// border and lets it slide along. A sweep ignores boxes the body already overlaps, so callers check
/// <see cref="IsLoaded(in Aabb)"/> first and keep such a body still.
/// </summary>
internal sealed class LoadedCollision(HostedWorld world) : ICollisionSource
{
    /// <summary>Half height of a wall. Far beyond any layout, so nothing passes above or below it.</summary>
    private const double WallExtent = 1e9;

    public void CollectBoxes(in Aabb region, List<Aabb> into)
    {
        world.Collision.CollectBoxes(in region, into);
        ChunkRange(in region, out ChunkPos first, out ChunkPos last);
        for (int cx = first.X; cx <= last.X; cx++)
        {
            for (int cz = first.Z; cz <= last.Z; cz++)
            {
                if (IsLoaded(cx, cz)) continue;
                double x = cx * (double)WorldLayout.ChunkSize;
                double z = cz * (double)WorldLayout.ChunkSize;
                into.Add(new Aabb(new Double3(x, -WallExtent, z),
                    new Double3(x + WorldLayout.ChunkSize, WallExtent, z + WorldLayout.ChunkSize)));
            }
        }
    }

    public bool HasSlopes => world.Collision.HasSlopes;

    public bool TryGround(int x, int z, double y, double down, out GroundTop top)
    {
        ChunkPos chunk = WorldLayout.ChunkOf(x, z);
        if (IsLoaded(chunk.X, chunk.Z)) return world.Collision.TryGround(x, z, y, down, out top);
        top = default;
        return false;
    }

    /// <summary>True when every column under the box is loaded.</summary>
    public bool IsLoaded(in Aabb box)
    {
        ChunkRange(in box, out ChunkPos first, out ChunkPos last);
        for (int cx = first.X; cx <= last.X; cx++)
        {
            for (int cz = first.Z; cz <= last.Z; cz++)
            {
                if (!IsLoaded(cx, cz)) return false;
            }
        }

        return true;
    }

    /// <summary>True when the saved data of a chunk column is in memory, or known to be damaged.</summary>
    public bool IsLoaded(int cx, int cz)
    {
        RegionPos region = WorldLayout.RegionOfChunk(new ChunkPos(cx, cz));
        return world.IsRegionResident(region) || world.Quarantined.Contains(region);
    }

    private static void ChunkRange(in Aabb box, out ChunkPos first, out ChunkPos last)
    {
        box.CellRange(out Int3 low, out Int3 high);
        first = WorldLayout.ChunkOf(low);
        last = WorldLayout.ChunkOf(high);
    }
}
