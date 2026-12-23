using System;
using System.Collections.Generic;
using RedStrata.Core.Collections;
using RedStrata.Core.Mathematics;
using RedStrata.Physics.Queries;

namespace RedStrata.Physics;

/// <summary>Where a ray meets an object of a <see cref="SolidSet"/>.</summary>
/// <param name="Id">The object, 0 for a miss.</param>
/// <param name="Tag">What the game gave to <see cref="SolidSet.Add"/>.</param>
/// <param name="Point">Point on the object.</param>
/// <param name="Normal">Side that was hit, pointing outwards.</param>
/// <param name="Distance">Metres from the origin of the ray.</param>
public readonly record struct SolidHit(int Id, long Tag, Double3 Point, Int3 Normal, double Distance);

/// <summary>
/// Solid objects that are not made of cells, such as buildings and rocks. Each is a group of boxes along the axes and does not
/// move: to move it, remove it and add it again. Bodies collide with them as with land.
/// </summary>
/// <remarks>
/// <para>
/// Nothing is saved. The game adds the objects of a region when it loads and removes them when it unloads.
/// </para>
/// <para>
/// An object may be added where a body stands. A <see cref="Character.CharacterController"/> then walks out of it, because a
/// sweep ignores what it already overlaps. A <see cref="Character.BodyMover"/> rises to the top when that is at most 8 m up, and
/// holds still otherwise. A rigid body is pushed out on the nearest side, and that can be down into the ground, where it stays
/// until the object goes. So look for bodies first, with <see cref="Bodies.PhysicsWorld.OverlapBodies"/>, and move them or
/// refuse the place.
/// </para>
/// <para>For the thread that owns the world. Queries allocate nothing, apart from the growth of a list of the caller.</para>
/// </remarks>
public sealed class SolidSet : ICollisionSource
{
    /// <summary>Most boxes of one object.</summary>
    public const int MaxBoxes = 256;

    /// <summary>Largest size of an object along X and Z in metres. Build something longer from several objects.</summary>
    public const double MaxLength = 512;

    /// <summary>Farthest coordinate of a box from 0.</summary>
    public const double MaxCoordinate = 1e8;

    private const double BucketSize = 16;

    /// <summary>Objects lie in the buckets that their bounds with this margin touch, so that rounding cannot miss one.</summary>
    private const double Margin = 1e-6;

    private struct Solid
    {
        public int Id;
        public long Tag;
        public Aabb Bounds;

        /// <summary>Null when the only box is <see cref="Bounds"/>.</summary>
        public Aabb[]? Boxes;
        public int MinX;
        public int MinZ;
        public int MaxX;
        public int MaxZ;
    }

    private struct Bucket
    {
        public int[]? Slots;
        public int Count;
    }

    private readonly LongMap<Bucket> _buckets = new();
    private readonly LongMap<int> _slotOf = new();

    /// <summary>The objects without gaps: removing one moves the last one into its place.</summary>
    private Solid[] _solids = Array.Empty<Solid>();
    private int _count;
    private int _lastId;

    /// <summary>Number of objects.</summary>
    public int Count => _count;

    /// <summary>Raised after an object was added or removed, with its bounds. Handlers must not change the set.</summary>
    public event Action<Aabb>? Changed;

    /// <summary>
    /// Adds an object and returns its id. Ids count up from 1 and never come again, so an old id cannot name another object.
    /// They mean nothing in another session: save your own numbers.
    /// </summary>
    /// <param name="boxes">1 to <see cref="MaxBoxes"/> boxes in world coordinates. They may overlap. The set keeps a copy.</param>
    /// <param name="tag">Any number of the game, for example the persistent id of an entity.</param>
    /// <exception cref="ArgumentException">A box is empty, not finite or too far away, or the object is too long.</exception>
    public int Add(ReadOnlySpan<Aabb> boxes, long tag)
    {
        if (boxes.IsEmpty || boxes.Length > MaxBoxes) throw new ArgumentException("An object has 1 to " + MaxBoxes + " boxes.", nameof(boxes));
        Aabb bounds = boxes[0];
        foreach (Aabb box in boxes)
        {
            if (!(box.Min.X < box.Max.X && box.Min.Y < box.Max.Y && box.Min.Z < box.Max.Z) || !IsNear(box.Min) || !IsNear(box.Max))
            {
                throw new ArgumentException("Box " + box + " is empty or lies too far away.", nameof(boxes));
            }

            bounds = new Aabb(Double3.Min(bounds.Min, box.Min), Double3.Max(bounds.Max, box.Max));
        }

        if (bounds.Size.X > MaxLength || bounds.Size.Z > MaxLength)
        {
            throw new ArgumentException("The object is longer than " + MaxLength + " m. Split it.", nameof(boxes));
        }

        if (_lastId == int.MaxValue) throw new InvalidOperationException("No ids are left.");
        if (_count == _solids.Length) Array.Resize(ref _solids, Math.Max(16, _count * 2));
        int slot = _count++;
        ref Solid solid = ref _solids[slot];
        solid = new Solid
        {
            Id = ++_lastId,
            Tag = tag,
            Bounds = bounds,
            Boxes = boxes.Length == 1 ? null : boxes.ToArray(),
            MinX = BucketOf(bounds.Min.X - Margin),
            MinZ = BucketOf(bounds.Min.Z - Margin),
            MaxX = BucketOf(bounds.Max.X + Margin),
            MaxZ = BucketOf(bounds.Max.Z + Margin),
        };
        _slotOf[solid.Id] = slot;
        for (int x = solid.MinX; x <= solid.MaxX; x++)
        {
            for (int z = solid.MinZ; z <= solid.MaxZ; z++)
            {
                ref Bucket bucket = ref _buckets.GetValueRefOrAddDefault(MathX.Pack(x, z), out _);
                bucket.Slots ??= new int[4];
                if (bucket.Count == bucket.Slots.Length) Array.Resize(ref bucket.Slots, bucket.Count * 2);
                bucket.Slots[bucket.Count++] = slot;
            }
        }

        int id = solid.Id;
        Changed?.Invoke(bounds);
        return id;
    }

    /// <summary>Removes an object. False when it is not there, also for an id that was removed before.</summary>
    public bool Remove(int id)
    {
        if (!_slotOf.TryGetValue(id, out int slot)) return false;
        Aabb bounds = _solids[slot].Bounds;
        ReplaceSlot(slot, -1);
        _slotOf.Remove(id);
        int last = --_count;
        if (slot != last)
        {
            ReplaceSlot(last, slot);
            _solids[slot] = _solids[last];
            _slotOf[_solids[slot].Id] = slot;
        }

        _solids[last] = default;
        Changed?.Invoke(bounds);
        return true;
    }

    /// <summary>Tag and bounds of an object. False when it is not there.</summary>
    public bool TryGet(int id, out long tag, out Aabb bounds)
    {
        if (_slotOf.TryGetValue(id, out int slot))
        {
            tag = _solids[slot].Tag;
            bounds = _solids[slot].Bounds;
            return true;
        }

        tag = 0;
        bounds = default;
        return false;
    }

    /// <summary>
    /// Finds the objects that a box overlaps; touching is not overlapping. Returns their number, which can be larger than
    /// <paramref name="ids"/>: then that is full and the rest is only counted. With an empty span it answers whether a place is
    /// free. The order is not defined.
    /// </summary>
    public int Overlap(in Aabb box, Span<int> ids)
    {
        int found = 0;
        var search = new Search(this, in box);
        while (search.Next(out int slot))
        {
            ref Solid solid = ref _solids[slot];
            if (!Overlaps(in solid, in box)) continue;
            if (found < ids.Length) ids[found] = solid.Id;
            found++;
        }

        return found;
    }

    /// <inheritdoc />
    public void CollectBoxes(in Aabb region, List<Aabb> into)
    {
        var search = new Search(this, in region);
        while (search.Next(out int slot))
        {
            ref Solid solid = ref _solids[slot];
            if (solid.Boxes is null)
            {
                into.Add(solid.Bounds);
                continue;
            }

            foreach (Aabb box in solid.Boxes)
            {
                if (box.Intersects(in region)) into.Add(box);
            }
        }
    }

    /// <summary>
    /// First object along a ray. A box that holds the origin is not hit. Of several objects at the same distance the one that
    /// was added first counts. False also when an argument is not finite or the direction is zero.
    /// </summary>
    /// <param name="origin">Start of the ray.</param>
    /// <param name="direction">Direction of any length.</param>
    /// <param name="maxDistance">Longest distance in metres.</param>
    /// <param name="hit">The hit, or a miss.</param>
    public bool TryRaycast(Double3 origin, Double3 direction, double maxDistance, out SolidHit hit)
    {
        hit = default;
        double length = direction.Length;
        if (_count == 0 || !origin.IsFinite || !(length > 0) || !double.IsFinite(length) || !(maxDistance >= 0) || !double.IsFinite(maxDistance)) return false;

        var ray = new Ray(origin, direction / length, maxDistance);
        Double3 d = ray.Direction;
        double crossed = (Math.Abs(d.X) + Math.Abs(d.Z)) * maxDistance / BucketSize;
        if (crossed >= _count || !IsNear(origin))
        {
            for (int i = 0; i < _count; i++) Test(ref ray, i); // fewer objects than buckets on the way
        }
        else
        {
            Walk(ref ray);
        }

        if (ray.Slot < 0) return false;
        ref Solid solid = ref _solids[ray.Slot];
        hit = new SolidHit(solid.Id, solid.Tag, origin + d * ray.Distance, ray.Normal, ray.Distance);
        return true;
    }

    private struct Ray(Double3 origin, Double3 direction, double maxDistance)
    {
        public readonly Double3 Origin = origin;
        public readonly Double3 Direction = direction;
        public double Distance = maxDistance;
        public Int3 Normal;
        public int Slot = -1;
    }

    /// <summary>Visits the buckets along the ray until the next one begins behind the hit.</summary>
    private void Walk(ref Ray ray)
    {
        int x = BucketOf(ray.Origin.X);
        int z = BucketOf(ray.Origin.Z);
        int stepX = Math.Sign(ray.Direction.X);
        int stepZ = Math.Sign(ray.Direction.Z);
        double enter = 0;
        while (enter <= ray.Distance)
        {
            if (_buckets.TryGetValue(MathX.Pack(x, z), out Bucket bucket))
            {
                for (int i = 0; i < bucket.Count; i++) Test(ref ray, bucket.Slots![i]);
            }

            // From the origin each time: a sum of steps would gather rounding errors.
            double nextX = stepX == 0 ? double.PositiveInfinity : ((x + (stepX > 0 ? 1 : 0)) * BucketSize - ray.Origin.X) / ray.Direction.X;
            double nextZ = stepZ == 0 ? double.PositiveInfinity : ((z + (stepZ > 0 ? 1 : 0)) * BucketSize - ray.Origin.Z) / ray.Direction.Z;
            enter = Math.Min(nextX, nextZ);
            if (double.IsPositiveInfinity(enter)) return;
            if (nextX <= nextZ) x += stepX;
            if (nextZ <= nextX) z += stepZ;
        }
    }

    private void Test(ref Ray ray, int slot)
    {
        ref Solid solid = ref _solids[slot];
        if (solid.Boxes is null)
        {
            TestBox(ref ray, slot, in solid.Bounds);
            return;
        }

        if (!RayBox.Reaches(ray.Origin, ray.Direction, in solid.Bounds, ray.Distance)) return;
        foreach (Aabb box in solid.Boxes) TestBox(ref ray, slot, in box);
    }

    private void TestBox(ref Ray ray, int slot, in Aabb box)
    {
        if (!RayBox.Hits(ray.Origin, ray.Direction, in box, ray.Distance, out double t, out int axis, out int side)) return;
        if (t == ray.Distance && ray.Slot >= 0 && _solids[ray.Slot].Id <= _solids[slot].Id) return;
        ray.Distance = t;
        ray.Slot = slot;
        ray.Normal = axis == 0 ? new Int3(side, 0, 0) : axis == 1 ? new Int3(0, side, 0) : new Int3(0, 0, side);
    }

    /// <summary>
    /// Turns the boxes of a model about the Y axis by quarter turns and moves them to a place in the world. One turn takes +Z to
    /// +X, as a yaw of PI/2 does for cameras and meshes. The result is exact: sides are swapped, not multiplied.
    /// </summary>
    /// <param name="model">Boxes around the origin of the model.</param>
    /// <param name="quarterTurns">Number of turns; negative ones turn the other way.</param>
    /// <param name="position">Where the origin of the model goes.</param>
    /// <param name="output">Takes as many boxes as <paramref name="model"/> has. May be the same span.</param>
    public static void Turn(ReadOnlySpan<Aabb> model, int quarterTurns, Double3 position, Span<Aabb> output)
    {
        if (output.Length < model.Length) throw new ArgumentException("The output is smaller than the model.", nameof(output));
        for (int i = 0; i < model.Length; i++)
        {
            Double3 a = model[i].Min;
            Double3 b = model[i].Max;
            Aabb turned = (quarterTurns & 3) switch
            {
                0 => model[i],
                1 => new Aabb(new Double3(a.Z, a.Y, -b.X), new Double3(b.Z, b.Y, -a.X)),
                2 => new Aabb(new Double3(-b.X, a.Y, -b.Z), new Double3(-a.X, b.Y, -a.Z)),
                _ => new Aabb(new Double3(-b.Z, a.Y, a.X), new Double3(-a.Z, b.Y, b.X)),
            };
            output[i] = turned.Offset(position);
        }
    }

    private static bool Overlaps(in Solid solid, in Aabb box)
    {
        if (solid.Boxes is null) return true; // the search compared the bounds
        foreach (Aabb part in solid.Boxes)
        {
            if (part.Intersects(in box)) return true;
        }

        return false;
    }

    private void ReplaceSlot(int slot, int by)
    {
        ref Solid solid = ref _solids[slot];
        for (int x = solid.MinX; x <= solid.MaxX; x++)
        {
            for (int z = solid.MinZ; z <= solid.MaxZ; z++)
            {
                long key = MathX.Pack(x, z);
                ref Bucket bucket = ref _buckets.GetValueRefOrAddDefault(key, out _);
                int at = Array.IndexOf(bucket.Slots!, slot, 0, bucket.Count);
                if (by >= 0)
                {
                    bucket.Slots![at] = by;
                    continue;
                }

                bucket.Slots![at] = bucket.Slots[--bucket.Count];
                if (bucket.Count == 0) _buckets.Remove(key);
            }
        }
    }

    private static int BucketOf(double coordinate) => MathX.FloorToInt(coordinate / BucketSize);

    private static bool IsNear(Double3 p) => Math.Abs(p.X) <= MaxCoordinate && Math.Abs(p.Y) <= MaxCoordinate && Math.Abs(p.Z) <= MaxCoordinate;

    /// <summary>
    /// The objects whose bounds a box overlaps, each once: an object in several buckets counts in the first one that the box and
    /// the object share. A box over more buckets than there are objects goes through the objects.
    /// </summary>
    private ref struct Search
    {
        private readonly SolidSet _set;
        private readonly Aabb _box;
        private readonly bool _all;
        private readonly int _minX;
        private readonly int _minZ;
        private readonly int _maxX;
        private readonly int _maxZ;
        private Bucket _bucket;
        private int _x;
        private int _z;
        private int _next;

        public Search(SolidSet set, in Aabb box)
        {
            _set = set;
            _box = box;
            double width = Math.Max(1, (box.Max.X - box.Min.X) / BucketSize) * Math.Max(1, (box.Max.Z - box.Min.Z) / BucketSize);
            _all = !(width < set._count) || !IsNear(box.Min) || !IsNear(box.Max);
            if (_all) return;
            _minX = _x = BucketOf(box.Min.X);
            _minZ = _z = BucketOf(box.Min.Z);
            _maxX = BucketOf(box.Max.X);
            _maxZ = BucketOf(box.Max.Z);
            set._buckets.TryGetValue(MathX.Pack(_x, _z), out _bucket);
        }

        public bool Next(out int slot)
        {
            while (_all)
            {
                slot = _next;
                if (slot >= _set._count) return false;
                _next++;
                if (_set._solids[slot].Bounds.Intersects(in _box)) return true;
            }

            while (true)
            {
                while (_next < _bucket.Count)
                {
                    slot = _bucket.Slots![_next++];
                    ref Solid solid = ref _set._solids[slot];
                    if (_x == Math.Max(_minX, solid.MinX) && _z == Math.Max(_minZ, solid.MinZ) && solid.Bounds.Intersects(in _box)) return true;
                }

                if (++_z > _maxZ)
                {
                    _z = _minZ;
                    if (++_x > _maxX)
                    {
                        _x = _maxX; // stays at the end when it is asked again
                        _z = _maxZ;
                        slot = -1;
                        return false;
                    }
                }

                _next = 0;
                if (!_set._buckets.TryGetValue(MathX.Pack(_x, _z), out _bucket)) _bucket = default;
            }
        }
    }
}
