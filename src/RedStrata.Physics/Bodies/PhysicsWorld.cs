using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;

namespace RedStrata.Physics.Bodies;

/// <summary>
/// Translation-only rigid-body world. Bodies collide with voxels (through <see cref="ICollisionSource"/>),
/// with each other, report trigger overlaps and feel buoyancy and drag inside an <see cref="IFluidSource"/>.
/// Rotation is not simulated in v1: boxes stay axis-aligned and spheres do not spin.
/// Not thread-safe; a world is stepped from one thread at a time.
/// </summary>
public sealed partial class PhysicsWorld
{
    private readonly ICollisionSource _collision;
    private readonly IFluidSource? _fluid;

    // Per-slot storage. Slots are reused through _freeSlots; arrays grow with EnsureCapacity.
    private readonly List<int> _freeSlots = new();
    private int _used;
    private int _liveCount;
    private int _capacity;
    private int[] _generation = Array.Empty<int>();
    private bool[] _alive = Array.Empty<bool>();
    private BodyShape[] _shape = Array.Empty<BodyShape>();
    private BodyMotion[] _motion = Array.Empty<BodyMotion>();
    private Double3[] _half = Array.Empty<Double3>();
    private Double3[] _pos = Array.Empty<Double3>();
    private Double3[] _vel = Array.Empty<Double3>();
    private Double3[] _pseudoVel = Array.Empty<Double3>();
    private double[] _invMass = Array.Empty<double>();
    private double[] _volume = Array.Empty<double>();
    private double[] _restitution = Array.Empty<double>();
    private double[] _friction = Array.Empty<double>();
    private double[] _damping = Array.Empty<double>();
    private double[] _gravityScale = Array.Empty<double>();
    private bool[] _trigger = Array.Empty<bool>();
    private bool[] _sleeping = Array.Empty<bool>();
    private double[] _sleepTime = Array.Empty<double>();
    private bool[] _grounded = Array.Empty<bool>();
    private uint[] _layer = Array.Empty<uint>();
    private uint[] _mask = Array.Empty<uint>();
    private ulong[] _userData = Array.Empty<ulong>();
    private double _maxExtent;

    // Step scratch state. Lists keep their capacity between steps so steady-state steps do not allocate.
    private readonly List<Contact> _contacts = new();
    private readonly List<long> _pairs = new();
    private List<long> _prevOverlaps = new();
    private List<long> _curOverlaps = new();
    private readonly List<TriggerEvent> _events = new();
    private readonly List<Aabb> _scratchBoxes = new();
    private readonly Dictionary<(int, int, int), int> _cells = new();
    private readonly List<int> _nodeBody = new();
    private readonly List<int> _nodeNext = new();

    /// <summary>Creates a world. Pass null for <paramref name="collision"/> to simulate without voxels.</summary>
    public PhysicsWorld(ICollisionSource? collision = null, IFluidSource? fluid = null)
    {
        _collision = collision ?? EmptyCollisionSource.Instance;
        _fluid = fluid;
    }

    /// <summary>World gravity in m/s². Default is (0, -9.81, 0).</summary>
    public Double3 Gravity { get; set; } = new(0, -9.81, 0);

    /// <summary>Scale of the fluid drag force. Drag acceleration is -FluidDrag * density * submerged * v / mass.</summary>
    public double FluidDrag { get; set; } = 1.0;

    /// <summary>Number of live bodies.</summary>
    public int BodyCount => _liveCount;

    /// <summary>True when the handle refers to a live body (not destroyed and not stale).</summary>
    public bool IsValid(BodyHandle body) =>
        body.Generation != 0 && body.Index >= 0 && body.Index < _used && _alive[body.Index] && _generation[body.Index] == body.Generation;

    /// <summary>Creates a body from a validated description and returns its handle.</summary>
    public BodyHandle CreateBody(in BodyDesc desc)
    {
        ValidateDesc(desc);

        int index;
        if (_freeSlots.Count > 0)
        {
            index = _freeSlots[_freeSlots.Count - 1];
            _freeSlots.RemoveAt(_freeSlots.Count - 1);
        }
        else
        {
            index = _used;
            EnsureCapacity(index + 1);
            _used++;
        }

        if (_generation[index] == 0) _generation[index] = 1;

        Double3 half = desc.Shape == BodyShape.Sphere
            ? new Double3(desc.Radius, desc.Radius, desc.Radius)
            : desc.HalfExtents;

        _alive[index] = true;
        _shape[index] = desc.Shape;
        _motion[index] = desc.Motion;
        _half[index] = half;
        _pos[index] = desc.Position;
        _vel[index] = desc.Motion == BodyMotion.Dynamic ? desc.Velocity : Double3.Zero;
        _invMass[index] = desc.Motion == BodyMotion.Dynamic ? 1.0 / desc.Mass : 0.0;
        _volume[index] = desc.Shape == BodyShape.Sphere
            ? 4.0 / 3.0 * Math.PI * desc.Radius * desc.Radius * desc.Radius
            : 8.0 * half.X * half.Y * half.Z;
        _restitution[index] = desc.Restitution;
        _friction[index] = desc.Friction;
        _damping[index] = desc.LinearDamping;
        _gravityScale[index] = desc.GravityScale;
        _trigger[index] = desc.IsTrigger;
        _sleeping[index] = false;
        _sleepTime[index] = 0;
        _grounded[index] = false;
        _layer[index] = desc.Layer;
        _mask[index] = desc.Mask;
        _userData[index] = desc.UserData;
        _maxExtent = Math.Max(_maxExtent, Math.Max(half.X, Math.Max(half.Y, half.Z)));
        _liveCount++;

        return new BodyHandle(index, _generation[index]);
    }

    /// <summary>
    /// Destroys a body and wakes the bodies asleep on it or beside it. Overlaps it was part of produce exit events on the next drain.
    /// </summary>
    public void DestroyBody(BodyHandle body)
    {
        RequireValid(body);
        int i = body.Index;
        NotifyBodyAt(i);

        int w = 0;
        for (int r = 0; r < _prevOverlaps.Count; r++)
        {
            long key = _prevOverlaps[r];
            int lo = (int)(key >> 32);
            int hi = (int)(key & 0xFFFFFFFFL);
            if (lo != i && hi != i)
            {
                _prevOverlaps[w++] = key;
                continue;
            }
            int trig = _trigger[lo] ? lo : hi;
            int other = trig == lo ? hi : lo;
            _events.Add(new TriggerEvent(Handle(trig), Handle(other), false));
        }
        _prevOverlaps.RemoveRange(w, _prevOverlaps.Count - w);

        if (_sleeping[i]) _sleepingCount--;
        _alive[i] = false;
        _pos[i] = Double3.Zero;
        _vel[i] = Double3.Zero;
        _invMass[i] = 0;
        _trigger[i] = false;
        _sleeping[i] = false;
        int next = _generation[i] + 1;
        _generation[i] = next == 0 ? 1 : next;
        _liveCount--;
        _freeSlots.Add(i);
    }

    /// <summary>Teleports a body and wakes it, and the bodies asleep where it was and where it is now.</summary>
    public void SetPosition(BodyHandle body, Double3 position)
    {
        RequireValid(body);
        if (!IsFinite(position)) throw new ArgumentOutOfRangeException(nameof(position), "Position must be finite.");
        int i = body.Index;
        if (_pos[i] != position)
        {
            NotifyBodyAt(i);
            _pos[i] = position;
            NotifyBodyAt(i);
        }

        Wake(i);
    }

    /// <summary>Sets the velocity of a dynamic or kinematic body and wakes it. Ignored for static bodies.</summary>
    public void SetVelocity(BodyHandle body, Double3 velocity)
    {
        RequireValid(body);
        if (!IsFinite(velocity)) throw new ArgumentOutOfRangeException(nameof(velocity), "Velocity must be finite.");
        int i = body.Index;
        if (_motion[i] == BodyMotion.Static) return;
        _vel[i] = velocity;
        Wake(i);
    }

    /// <summary>Adds an instantaneous impulse (kg·m/s) to a dynamic body and wakes it.</summary>
    public void ApplyImpulse(BodyHandle body, Double3 impulse)
    {
        RequireValid(body);
        if (!IsFinite(impulse)) throw new ArgumentOutOfRangeException(nameof(impulse), "Impulse must be finite.");
        int i = body.Index;
        if (_motion[i] != BodyMotion.Dynamic) return;
        _vel[i] += impulse * _invMass[i];
        Wake(i);
    }

    /// <summary>World position of the body centre.</summary>
    public Double3 GetPosition(BodyHandle body)
    {
        RequireValid(body);
        return _pos[body.Index];
    }

    /// <summary>Linear velocity of the body.</summary>
    public Double3 GetVelocity(BodyHandle body)
    {
        RequireValid(body);
        return _vel[body.Index];
    }

    /// <summary>True when a dynamic body is asleep. Non-dynamic bodies always return false.</summary>
    public bool IsSleeping(BodyHandle body)
    {
        RequireValid(body);
        return _sleeping[body.Index];
    }

    /// <summary>The user value supplied at creation.</summary>
    public ulong GetUserData(BodyHandle body)
    {
        RequireValid(body);
        return _userData[body.Index];
    }

    /// <summary>
    /// Appends the trigger enter/exit events produced by the last steps to <paramref name="into"/> and clears them.
    /// </summary>
    /// <returns>Number of events appended.</returns>
    public int DrainTriggerEvents(List<TriggerEvent> into)
    {
        int n = _events.Count;
        for (int i = 0; i < n; i++) into.Add(_events[i]);
        _events.Clear();
        return n;
    }

    /// <summary>
    /// Finds the nearest non-trigger body hit by the ray whose layer bits intersect <paramref name="layerMask"/>.
    /// Bodies that contain the origin are not reported. Ties go to the lower slot index.
    /// </summary>
    /// <param name="origin">Ray origin.</param>
    /// <param name="direction">Ray direction; normalised internally.</param>
    /// <param name="maxDistance">Largest reported distance.</param>
    /// <param name="layerMask">Layers to test against.</param>
    /// <param name="hit">Hit details when the method returns true.</param>
    public bool RaycastBodies(Double3 origin, Double3 direction, double maxDistance, uint layerMask, out BodyHit hit)
    {
        hit = default;
        double len = direction.Length;
        if (!(len > 0) || !double.IsFinite(len) || !(maxDistance >= 0) || !IsFinite(origin)) return false;
        Double3 d = direction / len;

        double best = maxDistance;
        int bestIndex = -1;
        Double3 bestNormal = default;
        for (int i = 0; i < _used; i++)
        {
            if (!_alive[i] || _trigger[i] || (_layer[i] & layerMask) == 0) continue;

            bool found = _shape[i] == BodyShape.Box
                ? RayBox(origin, d, _pos[i], _half[i], out double t, out Double3 n)
                : RaySphere(origin, d, _pos[i], _half[i].X, out t, out n);
            if (!found) continue;
            if (bestIndex < 0 ? t <= best : t < best)
            {
                best = t;
                bestIndex = i;
                bestNormal = n;
            }
        }

        if (bestIndex < 0) return false;
        hit = new BodyHit(Handle(bestIndex), best, origin + d * best, bestNormal);
        return true;
    }

    /// <summary>
    /// Appends every live body whose bounding box intersects <paramref name="region"/> to <paramref name="into"/>.
    /// This is a bounding-box test; it does not check exact shapes.
    /// </summary>
    /// <returns>Number of bodies appended.</returns>
    public int OverlapBodies(Aabb region, List<BodyHandle> into)
    {
        int count = 0;
        for (int i = 0; i < _used; i++)
        {
            if (!_alive[i]) continue;
            Aabb bounds = BodyBounds(i);
            if (!region.Intersects(bounds)) continue;
            into.Add(Handle(i));
            count++;
        }
        return count;
    }

    /// <summary>Appends every dynamic body that is not asleep to <paramref name="into"/>.</summary>
    /// <returns>Number of bodies appended.</returns>
    public int CopyAwakeBodies(List<BodyHandle> into)
    {
        ArgumentNullException.ThrowIfNull(into);
        int count = 0;
        for (int i = 0; i < _used; i++)
        {
            if (!_alive[i] || _motion[i] != BodyMotion.Dynamic || _sleeping[i]) continue;
            into.Add(Handle(i));
            count++;
        }
        return count;
    }

    private BodyHandle Handle(int index) => new(index, _generation[index]);

    private void RequireValid(BodyHandle body)
    {
        if (!IsValid(body)) throw new ArgumentException("Body handle is invalid or stale.", nameof(body));
    }

    private void Wake(int i)
    {
        if (_motion[i] != BodyMotion.Dynamic) return;
        if (_sleeping[i]) _sleepingCount--;
        _sleeping[i] = false;
        _sleepTime[i] = 0;
    }

    private Aabb BodyBounds(int i) => new(_pos[i] - _half[i], _pos[i] + _half[i]);

    private void EnsureCapacity(int needed)
    {
        if (needed <= _capacity) return;
        int cap = Math.Max(16, _capacity * 2);
        while (cap < needed) cap *= 2;

        Array.Resize(ref _generation, cap);
        Array.Resize(ref _alive, cap);
        Array.Resize(ref _shape, cap);
        Array.Resize(ref _motion, cap);
        Array.Resize(ref _half, cap);
        Array.Resize(ref _pos, cap);
        Array.Resize(ref _vel, cap);
        Array.Resize(ref _invMass, cap);
        Array.Resize(ref _volume, cap);
        Array.Resize(ref _restitution, cap);
        Array.Resize(ref _friction, cap);
        Array.Resize(ref _damping, cap);
        Array.Resize(ref _gravityScale, cap);
        Array.Resize(ref _trigger, cap);
        Array.Resize(ref _sleeping, cap);
        Array.Resize(ref _disturbed, cap);
        Array.Resize(ref _sleepTime, cap);
        Array.Resize(ref _grounded, cap);
        Array.Resize(ref _pseudoVel, cap);
        Array.Resize(ref _layer, cap);
        Array.Resize(ref _mask, cap);
        Array.Resize(ref _userData, cap);
        _capacity = cap;
    }

    private static void ValidateDesc(in BodyDesc d)
    {
        if ((byte)d.Shape > (byte)BodyShape.Sphere) throw new ArgumentOutOfRangeException(nameof(d), "Unknown shape.");
        if ((byte)d.Motion > (byte)BodyMotion.Static) throw new ArgumentOutOfRangeException(nameof(d), "Unknown motion.");
        if (d.Shape == BodyShape.Box)
        {
            Double3 h = d.HalfExtents;
            if (!IsFinite(h) || !(h.X > 0 && h.Y > 0 && h.Z > 0))
                throw new ArgumentOutOfRangeException(nameof(d), "Half extents must be finite and positive.");
        }
        else if (!(d.Radius > 0) || !double.IsFinite(d.Radius))
        {
            throw new ArgumentOutOfRangeException(nameof(d), "Radius must be finite and positive.");
        }
        if (d.Motion == BodyMotion.Dynamic && !(d.Mass > 0 && double.IsFinite(d.Mass)))
            throw new ArgumentOutOfRangeException(nameof(d), "Mass must be finite and positive.");
        if (!(d.Restitution >= 0 && d.Restitution <= 1)) throw new ArgumentOutOfRangeException(nameof(d), "Restitution must be in [0, 1].");
        if (!(d.Friction >= 0) || !double.IsFinite(d.Friction)) throw new ArgumentOutOfRangeException(nameof(d), "Friction must be finite and >= 0.");
        if (!(d.LinearDamping >= 0) || !double.IsFinite(d.LinearDamping)) throw new ArgumentOutOfRangeException(nameof(d), "Damping must be finite and >= 0.");
        if (!double.IsFinite(d.GravityScale)) throw new ArgumentOutOfRangeException(nameof(d), "Gravity scale must be finite.");
        if (!IsFinite(d.Position) || !IsFinite(d.Velocity)) throw new ArgumentOutOfRangeException(nameof(d), "Position and velocity must be finite.");
    }

    private static bool IsFinite(Double3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static bool RayBox(Double3 origin, Double3 d, Double3 c, Double3 h, out double t, out Double3 normal)
    {
        t = 0;
        normal = default;
        double tMin = double.NegativeInfinity;
        double tMax = double.PositiveInfinity;
        int axis = 0;
        double sign = 0;
        for (int k = 0; k < 3; k++)
        {
            double o = origin[k] - c[k];
            double dk = d[k];
            double hk = h[k];
            if (Math.Abs(dk) < 1e-15)
            {
                if (Math.Abs(o) > hk) return false;
                continue;
            }
            double t1 = (-hk - o) / dk;
            double t2 = (hk - o) / dk;
            double near = Math.Min(t1, t2);
            double far = Math.Max(t1, t2);
            if (near > tMin)
            {
                tMin = near;
                axis = k;
                sign = t1 <= t2 ? -1 : 1;
            }
            if (far < tMax) tMax = far;
            if (tMin > tMax) return false;
        }
        if (tMax < 0 || tMin < 0) return false;
        t = tMin;
        normal = axis == 0 ? new Double3(sign, 0, 0) : axis == 1 ? new Double3(0, sign, 0) : new Double3(0, 0, sign);
        return true;
    }

    private static bool RaySphere(Double3 origin, Double3 d, Double3 c, double r, out double t, out Double3 normal)
    {
        t = 0;
        normal = default;
        Double3 oc = origin - c;
        double b = Double3.Dot(oc, d);
        double cc = Double3.Dot(oc, oc) - r * r;
        double disc = b * b - cc;
        if (disc < 0) return false;
        t = -b - Math.Sqrt(disc);
        if (t < 0) return false;
        normal = (origin + d * t - c) / r;
        return true;
    }
}
