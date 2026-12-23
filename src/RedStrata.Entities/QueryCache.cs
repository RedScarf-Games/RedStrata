using System.Collections.Generic;

namespace RedStrata.Entities;

/// <summary>
/// Per-world cache of compiled queries keyed by their signature (With, Without, Write, exclusions).
/// Lookups compare against the builder's lists directly, so a cache hit allocates nothing.
/// Thread-safe: systems of one parallel batch build their queries at the same time.
/// </summary>
internal sealed class QueryCache
{
    private readonly Dictionary<int, List<Query>> _buckets = new();

    /// <summary>
    /// Returns the cached query for the signature, creating it on first use.
    /// <paramref name="extraA"/> and <paramref name="extraB"/> are appended to the without-set when not negative.
    /// </summary>
    internal Query Get(EntityWorld world, List<int> with, List<int> without, List<int> write,
        int extraA, int extraB)
    {
        int hash = Hash(with, without, write, extraA, extraB);
        lock (_buckets)
        {
            return GetLocked(world, with, without, write, extraA, extraB, hash);
        }
    }

    private Query GetLocked(EntityWorld world, List<int> with, List<int> without, List<int> write,
        int extraA, int extraB, int hash)
    {
        List<Query>? bucket;
        if (_buckets.TryGetValue(hash, out bucket))
        {
            for (int i = 0; i < bucket.Count; i++)
            {
                Query q = bucket[i];
                if (SameSequence(q.WithTypes, with, -1, -1)
                    && SameSequence(q.WriteTypes, write, -1, -1)
                    && SameSequence(q.WithoutTypes, without, extraA, extraB))
                {
                    return q;
                }
            }
        }
        else
        {
            bucket = new List<Query>(1);
            _buckets[hash] = bucket;
        }

        int extras = (extraA >= 0 ? 1 : 0) + (extraB >= 0 ? 1 : 0);
        int[] withoutArr = new int[without.Count + extras];
        without.CopyTo(withoutArr, 0);
        int at = without.Count;
        if (extraA >= 0) withoutArr[at++] = extraA;
        if (extraB >= 0) withoutArr[at] = extraB;

        var created = new Query(world, with.ToArray(), withoutArr, write.ToArray());
        bucket.Add(created);
        return created;
    }

    private static bool SameSequence(int[] arr, List<int> list, int extraA, int extraB)
    {
        int extras = (extraA >= 0 ? 1 : 0) + (extraB >= 0 ? 1 : 0);
        if (arr.Length != list.Count + extras)
        {
            return false;
        }
        for (int i = 0; i < list.Count; i++)
        {
            if (arr[i] != list[i]) return false;
        }
        int at = list.Count;
        if (extraA >= 0 && arr[at++] != extraA) return false;
        if (extraB >= 0 && arr[at] != extraB) return false;
        return true;
    }

    private static int Hash(List<int> with, List<int> without, List<int> write, int extraA, int extraB)
    {
        unchecked
        {
            int h = 3;
            h = h * 31 + with.Count;
            for (int i = 0; i < with.Count; i++) h = h * 31 + with[i];
            h = h * 31 + write.Count;
            for (int i = 0; i < write.Count; i++) h = h * 31 + write[i] * 7;
            h = h * 31 + without.Count;
            for (int i = 0; i < without.Count; i++) h = h * 31 + without[i] * 13;
            h = h * 31 + extraA;
            h = h * 31 + extraB;
            return h;
        }
    }
}
