using System;
using System.Collections.Generic;

namespace RedStrata.World.Regions;

/// <summary>
/// Axis-aligned rectangular land claims over the cell grid, indexed per chunk.
/// Rectangles are inclusive on both ends and never overlap, whatever their owner.
/// Enumeration is always sorted by claim id so results are deterministic.
/// </summary>
public sealed class ClaimIndex
{
    /// <summary>A claim: owner, id and an inclusive cell rectangle.</summary>
    public readonly record struct Claim(ulong Owner, ulong Id, int MinX, int MinZ, int MaxX, int MaxZ)
    {
        /// <summary>Width of the claim in cells along X.</summary>
        public int Width => MaxX - MinX + 1;

        /// <summary>Depth of the claim in cells along Z.</summary>
        public int Depth => MaxZ - MinZ + 1;

        /// <summary>True when the cell (x, z) lies inside the claim.</summary>
        public bool Contains(int x, int z) => x >= MinX && x <= MaxX && z >= MinZ && z <= MaxZ;
    }

    private readonly Dictionary<ulong, Claim> _claims = new();
    private readonly Dictionary<long, List<ulong>> _buckets = new();

    /// <summary>Number of claims currently stored.</summary>
    public int Count => _claims.Count;

    /// <summary>
    /// Adds a claim. Returns false (and changes nothing) when the id is already used or the
    /// rectangle overlaps an existing claim. Throws when the rectangle is inverted.
    /// </summary>
    public bool Add(ulong owner, ulong id, int minX, int minZ, int maxX, int maxZ)
    {
        ValidateRect(minX, minZ, maxX, maxZ);
        if (_claims.ContainsKey(id) || Overlaps(minX, minZ, maxX, maxZ, id))
        {
            return false;
        }

        var claim = new Claim(owner, id, minX, minZ, maxX, maxZ);
        _claims[id] = claim;
        Index(claim);
        return true;
    }

    /// <summary>Removes a claim by id. Returns false when no such claim exists.</summary>
    public bool Remove(ulong id)
    {
        if (!_claims.TryGetValue(id, out Claim claim))
        {
            return false;
        }

        Unindex(claim);
        _claims.Remove(id);
        return true;
    }

    /// <summary>
    /// Replaces the rectangle of an existing claim (for example 17 m to 33 m). The new rectangle
    /// keeps the same owner and id and must not overlap other claims. Returns false when the id
    /// is unknown or the new rectangle overlaps another claim; the claim is then unchanged.
    /// </summary>
    public bool Resize(ulong id, int minX, int minZ, int maxX, int maxZ)
    {
        ValidateRect(minX, minZ, maxX, maxZ);
        if (!_claims.TryGetValue(id, out Claim old))
        {
            return false;
        }

        if (Overlaps(minX, minZ, maxX, maxZ, id))
        {
            return false;
        }

        Unindex(old);
        var claim = new Claim(old.Owner, id, minX, minZ, maxX, maxZ);
        _claims[id] = claim;
        Index(claim);
        return true;
    }

    /// <summary>Tries to get a claim by id.</summary>
    public bool TryGet(ulong id, out Claim claim) => _claims.TryGetValue(id, out claim);

    /// <summary>Returns the claim covering cell (x, z), if any. Uses the per-chunk bucket index.</summary>
    public bool TryClaimAt(int x, int z, out Claim claim)
    {
        if (_buckets.TryGetValue(ChunkKey(CellToChunk(x), CellToChunk(z)), out List<ulong>? ids))
        {
            for (int i = 0; i < ids.Count; i++)
            {
                Claim candidate = _claims[ids[i]];
                if (candidate.Contains(x, z))
                {
                    claim = candidate;
                    return true;
                }
            }
        }

        claim = default;
        return false;
    }

    /// <summary>
    /// Appends every claim touching chunk (chunkX, chunkZ) to <paramref name="output"/>, sorted by id.
    /// The list is cleared first.
    /// </summary>
    public void ClaimsInChunk(int chunkX, int chunkZ, List<Claim> output)
    {
        output.Clear();
        if (!_buckets.TryGetValue(ChunkKey(chunkX, chunkZ), out List<ulong>? ids))
        {
            return;
        }

        for (int i = 0; i < ids.Count; i++)
        {
            output.Add(_claims[ids[i]]);
        }

        output.Sort(static (a, b) => a.Id.CompareTo(b.Id));
    }

    /// <summary>
    /// Appends every claim touching region (regionX, regionZ) to <paramref name="output"/>, sorted by id
    /// and without duplicates. The list is cleared first.
    /// </summary>
    public void ClaimsInRegion(int regionX, int regionZ, List<Claim> output)
    {
        output.Clear();
        int baseX = regionX * WorldLayout.RegionChunks;
        int baseZ = regionZ * WorldLayout.RegionChunks;
        for (int cz = 0; cz < WorldLayout.RegionChunks; cz++)
        {
            for (int cx = 0; cx < WorldLayout.RegionChunks; cx++)
            {
                if (!_buckets.TryGetValue(ChunkKey(baseX + cx, baseZ + cz), out List<ulong>? ids))
                {
                    continue;
                }

                for (int i = 0; i < ids.Count; i++)
                {
                    Claim claim = _claims[ids[i]];
                    if (!ContainsId(output, claim.Id))
                    {
                        output.Add(claim);
                    }
                }
            }
        }

        output.Sort(static (a, b) => a.Id.CompareTo(b.Id));
    }

    private bool Overlaps(int minX, int minZ, int maxX, int maxZ, ulong ignoreId)
    {
        int cx0 = CellToChunk(minX), cx1 = CellToChunk(maxX);
        int cz0 = CellToChunk(minZ), cz1 = CellToChunk(maxZ);
        for (int cz = cz0; cz <= cz1; cz++)
        {
            for (int cx = cx0; cx <= cx1; cx++)
            {
                if (!_buckets.TryGetValue(ChunkKey(cx, cz), out List<ulong>? ids))
                {
                    continue;
                }

                for (int i = 0; i < ids.Count; i++)
                {
                    ulong otherId = ids[i];
                    if (otherId == ignoreId)
                    {
                        continue;
                    }

                    Claim other = _claims[otherId];
                    if (other.MinX <= maxX && other.MaxX >= minX && other.MinZ <= maxZ && other.MaxZ >= minZ)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private void Index(Claim claim)
    {
        int cx1 = CellToChunk(claim.MaxX), cz1 = CellToChunk(claim.MaxZ);
        for (int cz = CellToChunk(claim.MinZ); cz <= cz1; cz++)
        {
            for (int cx = CellToChunk(claim.MinX); cx <= cx1; cx++)
            {
                long key = ChunkKey(cx, cz);
                if (!_buckets.TryGetValue(key, out List<ulong>? ids))
                {
                    ids = new List<ulong>(2);
                    _buckets[key] = ids;
                }

                ids.Add(claim.Id);
            }
        }
    }

    private void Unindex(Claim claim)
    {
        int cx1 = CellToChunk(claim.MaxX), cz1 = CellToChunk(claim.MaxZ);
        for (int cz = CellToChunk(claim.MinZ); cz <= cz1; cz++)
        {
            for (int cx = CellToChunk(claim.MinX); cx <= cx1; cx++)
            {
                long key = ChunkKey(cx, cz);
                if (_buckets.TryGetValue(key, out List<ulong>? ids))
                {
                    ids.Remove(claim.Id);
                    if (ids.Count == 0)
                    {
                        _buckets.Remove(key);
                    }
                }
            }
        }
    }

    private static void ValidateRect(int minX, int minZ, int maxX, int maxZ)
    {
        if (maxX < minX)
        {
            throw new ArgumentOutOfRangeException(nameof(maxX), "maxX must be >= minX.");
        }

        if (maxZ < minZ)
        {
            throw new ArgumentOutOfRangeException(nameof(maxZ), "maxZ must be >= minZ.");
        }
    }

    private static bool ContainsId(List<Claim> list, ulong id)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Id == id)
            {
                return true;
            }
        }

        return false;
    }

    private static int CellToChunk(int cell) => WorldLayout.CellToChunkCoord(cell);

    private static long ChunkKey(int cx, int cz) => ((long)cx << 32) | (uint)cz;
}
