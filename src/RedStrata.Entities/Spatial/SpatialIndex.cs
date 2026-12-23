using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RedStrata.Core.Collections;
using RedStrata.Core.Mathematics;

namespace RedStrata.Entities.Spatial;

/// <summary>
/// Horizontal uniform grid of buckets (X/Z plane) for entity positions, with an optional vertical
/// tolerance filter applied to radius and nearest queries.
/// </summary>
/// <remarks>
/// Results are deterministic: radius and nearest queries are sorted by squared distance then id,
/// AABB queries are sorted by id. Sorting is an in-place heapsort over a reusable scratch buffer.
/// Steady-state updates and queries do not allocate once buckets and buffers have grown.
/// Empty buckets are retained until <see cref="Clear"/>. Instances hold no static state.
/// </remarks>
public sealed class SpatialIndex
{
    /// <summary>Default bucket edge length in metres.</summary>
    public const double DefaultBucketSize = 64.0;

    private struct Entry
    {
        public ulong Id;
        public Double3 Position;
        public long Bucket;
        public int Slot;
    }

    private sealed class Bucket
    {
        public int[] Items = new int[4];
        public int Count;
    }

    private struct Candidate
    {
        public double D2;
        public ulong Id;
    }

    private readonly struct Query
    {
        public readonly bool IsBox;
        public readonly Double3 Center;
        public readonly double Radius2;
        public readonly double Vertical;
        public readonly Aabb Box;

        public Query(bool isBox, Double3 center, double radius2, double vertical, Aabb box)
        {
            IsBox = isBox;
            Center = center;
            Radius2 = radius2;
            Vertical = vertical;
            Box = box;
        }
    }

    private readonly double _bucketSize;
    private readonly double _invBucketSize;
    private Entry[] _entries = new Entry[64];
    private int _count;
    private readonly LongMap<int> _idToIndex = new();
    private readonly LongMap<Bucket> _buckets = new();
    private Candidate[] _scratch = new Candidate[64];
    private int _scratchCount;
    private double _verticalTolerance = double.PositiveInfinity;

    /// <summary>Creates an empty index with the given bucket edge length in metres.</summary>
    /// <param name="bucketSize">Positive, finite bucket edge length in metres.</param>
    public SpatialIndex(double bucketSize = DefaultBucketSize)
    {
        if (!(bucketSize > 0) || double.IsInfinity(bucketSize))
        {
            throw new ArgumentOutOfRangeException(nameof(bucketSize), "Bucket size must be positive and finite.");
        }

        _bucketSize = bucketSize;
        _invBucketSize = 1.0 / bucketSize;
    }

    /// <summary>Bucket edge length in metres.</summary>
    public double BucketSize => _bucketSize;

    /// <summary>Number of entries stored.</summary>
    public int Count => _count;

    /// <summary>
    /// Maximum absolute Y difference accepted by radius and nearest queries. Default is positive infinity
    /// (no vertical filter). Must be non-negative or positive infinity. AABB queries use the box directly.
    /// </summary>
    public double VerticalTolerance
    {
        get => _verticalTolerance;
        set
        {
            if (!(value >= 0))
            {
                throw new ArgumentOutOfRangeException(nameof(value), "Vertical tolerance must be non-negative.");
            }

            _verticalTolerance = value;
        }
    }

    /// <summary>Adds an entry. Throws <see cref="ArgumentException"/> if the id is already present.</summary>
    public void Insert(ulong id, Double3 position)
    {
        ValidatePosition(position);
        long key = unchecked((long)id);
        if (_idToIndex.ContainsKey(key))
        {
            throw new ArgumentException("Id is already present in the index.", nameof(id));
        }

        if (_count == _entries.Length)
        {
            Array.Resize(ref _entries, _entries.Length * 2);
        }

        int index = _count++;
        BucketOf(position, out int bx, out int bz);
        _entries[index] = new Entry { Id = id, Position = position, Bucket = Key(bx, bz), Slot = 0 };
        _idToIndex.GetValueRefOrAddDefault(key, out _) = index;
        AddToBucket(_entries[index].Bucket, index);
    }

    /// <summary>
    /// Moves an entry. The entry changes bucket only when the new position falls in a different bucket.
    /// Returns <c>false</c> if the id is not present.
    /// </summary>
    public bool Update(ulong id, Double3 position)
    {
        ValidatePosition(position);
        if (!_idToIndex.TryGetValue(unchecked((long)id), out int index))
        {
            return false;
        }

        BucketOf(position, out int bx, out int bz);
        long key = Key(bx, bz);
        ref Entry e = ref _entries[index];
        e.Position = position;
        if (key != e.Bucket)
        {
            RemoveFromBucket(index);
            e.Bucket = key;
            AddToBucket(key, index);
        }

        return true;
    }

    /// <summary>Removes an entry. Returns <c>false</c> if the id is not present.</summary>
    public bool Remove(ulong id)
    {
        long key = unchecked((long)id);
        if (!_idToIndex.TryGetValue(key, out int index))
        {
            return false;
        }

        RemoveFromBucket(index);
        _idToIndex.Remove(key);

        int last = _count - 1;
        if (index != last)
        {
            _entries[index] = _entries[last];
            _idToIndex.GetValueRefOrAddDefault(unchecked((long)_entries[index].Id), out _) = index;
            ref Bucket b = ref _buckets.GetValueRefOrNullRef(_entries[index].Bucket);
            b.Items[_entries[index].Slot] = index;
        }

        _entries[last] = default;
        _count = last;
        return true;
    }

    /// <summary>True if the id is present.</summary>
    public bool Contains(ulong id) => _idToIndex.ContainsKey(unchecked((long)id));

    /// <summary>Gets the stored position for an id.</summary>
    public bool TryGetPosition(ulong id, out Double3 position)
    {
        if (_idToIndex.TryGetValue(unchecked((long)id), out int index))
        {
            position = _entries[index].Position;
            return true;
        }

        position = default;
        return false;
    }

    /// <summary>Removes all entries and buckets.</summary>
    public void Clear()
    {
        _count = 0;
        _idToIndex.Clear();
        _buckets.Clear();
        Array.Clear(_entries);
    }

    /// <summary>
    /// Appends ids within <paramref name="radius"/> of <paramref name="center"/> (inclusive, X/Y/Z distance,
    /// honouring <see cref="VerticalTolerance"/>), sorted by distance then id. Returns the number appended.
    /// A negative radius appends nothing.
    /// </summary>
    public int QueryRadius(Double3 center, double radius, List<ulong> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        ValidatePosition(center);
        if (!(radius >= 0))
        {
            return 0;
        }

        return CollectRadius(center, radius, int.MaxValue, results);
    }

    /// <summary>
    /// Appends ids inside <paramref name="box"/> (using <see cref="Aabb.Contains"/> semantics), sorted by id.
    /// Returns the number appended.
    /// </summary>
    public int QueryAabb(in Aabb box, List<ulong> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var q = new Query(true, default, 0, 0, box);
        Collect(in q, box.Min.X, box.Max.X, box.Min.Z, box.Max.Z);
        HeapSort(_scratchCount);
        return Append(results, _scratchCount);
    }

    /// <summary>
    /// Appends up to <paramref name="maxCount"/> nearest ids within <paramref name="maxRadius"/>, sorted by
    /// distance then id. Returns the number appended. Cost is proportional to the number of entries within
    /// <paramref name="maxRadius"/>, not just to the K returned.
    /// </summary>
    public int Nearest(Double3 center, int maxCount, double maxRadius, List<ulong> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        ValidatePosition(center);
        if (maxCount <= 0 || !(maxRadius >= 0))
        {
            return 0;
        }

        return CollectRadius(center, maxRadius, maxCount, results);
    }

    /// <summary>
    /// Visits every entry in the bucket (bx, bz) in storage order. Storage order is not sorted.
    /// Returns <c>false</c> if the visitor stopped the iteration.
    /// </summary>
    public bool ForEachInBucket<TVisitor>(int bx, int bz, ref TVisitor visitor) where TVisitor : struct, ISpatialVisitor
    {
        ref Bucket b = ref _buckets.GetValueRefOrNullRef(Key(bx, bz));
        if (Unsafe.IsNullRef(ref b))
        {
            return true;
        }

        for (int i = 0; i < b.Count; i++)
        {
            ref Entry e = ref _entries[b.Items[i]];
            if (!visitor.Visit(e.Id, e.Position))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Visits every bucket in the square of <c>(2 * radiusBuckets + 1)</c> buckets centred on
    /// (<paramref name="centerBx"/>, <paramref name="centerBz"/>), in row-major (bx, then bz) order.
    /// Returns <c>false</c> if the visitor stopped the iteration.
    /// </summary>
    public bool ForEachInBuckets<TVisitor>(int centerBx, int centerBz, int radiusBuckets, ref TVisitor visitor)
        where TVisitor : struct, ISpatialVisitor
    {
        if (radiusBuckets < 0)
        {
            return true;
        }

        int x0 = centerBx - radiusBuckets;
        int x1 = centerBx + radiusBuckets;
        int z0 = centerBz - radiusBuckets;
        int z1 = centerBz + radiusBuckets;
        for (int bx = x0; bx <= x1; bx++)
        {
            for (int bz = z0; bz <= z1; bz++)
            {
                if (!ForEachInBucket(bx, bz, ref visitor))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>Bucket coordinates containing a position.</summary>
    public void BucketOf(Double3 p, out int bx, out int bz)
    {
        bx = ToBucket(p.X * _invBucketSize);
        bz = ToBucket(p.Z * _invBucketSize);
    }

    private int CollectRadius(Double3 center, double radius, int limit, List<ulong> results)
    {
        var q = new Query(false, center, radius * radius, _verticalTolerance, default);
        Collect(in q, center.X - radius, center.X + radius, center.Z - radius, center.Z + radius);
        HeapSort(_scratchCount);
        return Append(results, Math.Min(limit, _scratchCount));
    }

    private void Collect(in Query q, double x0, double x1, double z0, double z1)
    {
        _scratchCount = 0;
        int bx0 = ToBucket(x0 * _invBucketSize);
        int bx1 = ToBucket(x1 * _invBucketSize);
        int bz0 = ToBucket(z0 * _invBucketSize);
        int bz1 = ToBucket(z1 * _invBucketSize);
        long cells = ((long)bx1 - bx0 + 1) * ((long)bz1 - bz0 + 1);

        if (cells <= _buckets.Count)
        {
            for (int bx = bx0; bx <= bx1; bx++)
            {
                for (int bz = bz0; bz <= bz1; bz++)
                {
                    ref Bucket b = ref _buckets.GetValueRefOrNullRef(Key(bx, bz));
                    if (!Unsafe.IsNullRef(ref b))
                    {
                        ScanBucket(b, in q);
                    }
                }
            }
        }
        else
        {
            foreach (KeyValuePair<long, Bucket> kv in _buckets)
            {
                int bx = (int)(kv.Key >> 32);
                int bz = (int)kv.Key;
                if (bx >= bx0 && bx <= bx1 && bz >= bz0 && bz <= bz1)
                {
                    ScanBucket(kv.Value, in q);
                }
            }
        }
    }

    private void ScanBucket(Bucket b, in Query q)
    {
        for (int i = 0; i < b.Count; i++)
        {
            ref Entry e = ref _entries[b.Items[i]];
            double d2;
            if (q.IsBox)
            {
                if (!q.Box.Contains(e.Position))
                {
                    continue;
                }

                d2 = 0;
            }
            else
            {
                double dy = Math.Abs(e.Position.Y - q.Center.Y);
                if (dy > q.Vertical)
                {
                    continue;
                }

                double dx = e.Position.X - q.Center.X;
                double dz = e.Position.Z - q.Center.Z;
                d2 = dx * dx + dy * dy + dz * dz;
                if (d2 > q.Radius2)
                {
                    continue;
                }
            }

            if (_scratchCount == _scratch.Length)
            {
                Array.Resize(ref _scratch, _scratch.Length * 2);
            }

            _scratch[_scratchCount++] = new Candidate { D2 = d2, Id = e.Id };
        }
    }

    private int Append(List<ulong> results, int n)
    {
        for (int i = 0; i < n; i++)
        {
            results.Add(_scratch[i].Id);
        }

        return n;
    }

    private void AddToBucket(long key, int index)
    {
        ref Bucket slot = ref _buckets.GetValueRefOrAddDefault(key, out _);
        slot ??= new Bucket();
        Bucket b = slot;
        if (b.Count == b.Items.Length)
        {
            Array.Resize(ref b.Items, b.Items.Length * 2);
        }

        b.Items[b.Count] = index;
        _entries[index].Slot = b.Count;
        b.Count++;
    }

    private void RemoveFromBucket(int index)
    {
        ref Entry e = ref _entries[index];
        ref Bucket b = ref _buckets.GetValueRefOrNullRef(e.Bucket);
        int last = --b.Count;
        int s = e.Slot;
        if (s != last)
        {
            int moved = b.Items[last];
            b.Items[s] = moved;
            _entries[moved].Slot = s;
        }
    }

    private static long Key(int bx, int bz) => ((long)bx << 32) | (uint)bz;

    private static int ToBucket(double v)
    {
        double f = Math.Floor(v);
        if (f <= int.MinValue)
        {
            return int.MinValue;
        }

        if (f >= int.MaxValue)
        {
            return int.MaxValue;
        }

        return (int)f;
    }

    private static void ValidatePosition(Double3 p)
    {
        if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(p), "Position components must be finite.");
        }
    }

    private static bool Less(in Candidate a, in Candidate b) =>
        a.D2 < b.D2 || (a.D2 == b.D2 && a.Id < b.Id);

    /// <summary>In-place heapsort of the first <paramref name="n"/> scratch candidates by (D2, Id).</summary>
    private void HeapSort(int n)
    {
        Span<Candidate> s = _scratch.AsSpan(0, n);
        for (int i = n / 2 - 1; i >= 0; i--)
        {
            SiftDown(s, i, n);
        }

        for (int end = n - 1; end > 0; end--)
        {
            (s[0], s[end]) = (s[end], s[0]);
            SiftDown(s, 0, end);
        }
    }

    private static void SiftDown(Span<Candidate> s, int i, int n)
    {
        while (true)
        {
            int l = 2 * i + 1;
            if (l >= n)
            {
                return;
            }

            int c = l;
            if (l + 1 < n && Less(in s[c], in s[l + 1]))
            {
                c = l + 1;
            }

            if (!Less(in s[i], in s[c]))
            {
                return;
            }

            (s[i], s[c]) = (s[c], s[i]);
            i = c;
        }
    }
}
