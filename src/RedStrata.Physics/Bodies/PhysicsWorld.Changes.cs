using System;
using System.Collections.Generic;
using RedStrata.Core.Collections;
using RedStrata.Core.Mathematics;

namespace RedStrata.Physics.Bodies;

/// <summary>Changes that only sleeping bodies must be told about: of the collision and fluid sources, and of the bodies that hold them.</summary>
public sealed partial class PhysicsWorld
{
    /// <summary>A body this close to a change wakes, and one this close to a body that woke. Resting bodies overlap or touch.</summary>
    private const double WakeReach = 0.05;

    /// <summary>Changes between two steps are kept per cube of this size, as the box around those in it.</summary>
    private const double CubeSize = 4;

    /// <summary>A change over more cubes, such as a region, is kept as a whole.</summary>
    private const int MaxCubesOfChange = 32;

    /// <summary>What does not fit widens the last large change, which only wakes more bodies.</summary>
    private const int MaxCubes = 4096;
    private const int MaxLargeChanges = 16;

    private readonly LongMap<Aabb> _changes = new();
    private readonly Aabb[] _largeChanges = new Aabb[MaxLargeChanges];
    private int _largeCount;
    private int _sleepingCount;

    /// <summary>Bodies that woke because of a change and have not woken the sleepers that lean on them.</summary>
    private bool[] _disturbed = Array.Empty<bool>();
    private int _disturbedCount;

    /// <summary>
    /// Tells that the collision or fluid source gives another answer inside a box. Bodies asleep in it or at its border wake in
    /// the next step, and with them the sleeping bodies that lean on them. A call costs almost nothing while no body sleeps.
    /// </summary>
    public void NotifyChanged(in Aabb region)
    {
        if (_sleepingCount == 0) return;
        var cubes = new CubeRange(in region);
        if (cubes.Count > MaxCubesOfChange || _changes.Count + cubes.Count > MaxCubes)
        {
            if (_largeCount < MaxLargeChanges) _largeChanges[_largeCount++] = region;
            else _largeChanges[_largeCount - 1] = Union(in _largeChanges[_largeCount - 1], in region);
            return;
        }

        for (int x = cubes.First.X; x <= cubes.Last.X; x++)
        {
            for (int y = cubes.First.Y; y <= cubes.Last.Y; y++)
            {
                for (int z = cubes.First.Z; z <= cubes.Last.Z; z++)
                {
                    ref Aabb box = ref _changes.GetValueRefOrAddDefault(CubeKey(x, y, z), out bool existed);
                    box = existed ? Union(in box, in region) : region;
                }
            }
        }
    }

    /// <summary>The cubes that a box overlaps.</summary>
    private readonly struct CubeRange
    {
        public readonly Int3 First;
        public readonly Int3 Last;

        public CubeRange(in Aabb box) => new Aabb(box.Min / CubeSize, box.Max / CubeSize).CellRange(out First, out Last);

        public double Count => (Last.X - (double)First.X + 1) * (Last.Y - (double)First.Y + 1) * (Last.Z - (double)First.Z + 1);
    }

    /// <summary>Cubes 8000 km apart share a key. A body then wakes for nothing.</summary>
    private static long CubeKey(int x, int y, int z) => ((long)(x & 0x1FFFFF) << 42) | ((long)(y & 0x1FFFFF) << 21) | (uint)(z & 0x1FFFFF);

    private static Aabb Union(in Aabb a, in Aabb b) => new(Double3.Min(a.Min, b.Min), Double3.Max(a.Max, b.Max));

    /// <summary>A body comes to or goes from where it is now. A trigger holds nothing.</summary>
    private void NotifyBodyAt(int i)
    {
        if (!_trigger[i]) NotifyChanged(BodyBounds(i));
    }

    /// <summary>
    /// Bodies that are about to move. A kinematic one can leave a sleeper or run into it, which no contact tells. A dynamic one
    /// matters to what lies on top of it: that would stay in the air when the lower body is pushed away.
    /// </summary>
    private void NotifyMovers(double dt)
    {
        if (_sleepingCount == 0) return;
        for (int i = 0; i < _used; i++)
        {
            if (!_alive[i] || _trigger[i] || _motion[i] == BodyMotion.Static || _vel[i] == Double3.Zero) continue;
            Aabb bounds = BodyBounds(i);
            if (_motion[i] == BodyMotion.Kinematic)
            {
                NotifyChanged(bounds.Sweep(_vel[i] * dt));
            }
            else if (_vel[i].Length >= WakeSpeed && !_sleeping[i])
            {
                // Narrower than the body, so that one beside it, which is widened for the test, sleeps on.
                double x = Math.Max(0, _half[i].X - WakeReach);
                double z = Math.Max(0, _half[i].Z - WakeReach);
                NotifyChanged(new Aabb(new Double3(_pos[i].X - x, bounds.Max.Y, _pos[i].Z - z), new Double3(_pos[i].X + x, bounds.Max.Y, _pos[i].Z + z)));
            }
        }
    }

    private void WakeAtChanges()
    {
        if (_changes.Count == 0 && _largeCount == 0) return;
        for (int i = 0; i < _used && _sleepingCount > 0; i++)
        {
            if (_sleeping[i] && IsChanged(BodyBounds(i).Expand(WakeReach))) Disturb(i);
        }

        if (_changes.Count > 0) _changes.Clear();
        _largeCount = 0;
    }

    private bool IsChanged(in Aabb bounds)
    {
        for (int k = 0; k < _largeCount; k++)
        {
            if (bounds.Intersects(in _largeChanges[k])) return true;
        }

        if (_changes.Count == 0) return false;
        var cubes = new CubeRange(in bounds);
        if (cubes.Count > _changes.Count)
        {
            foreach (KeyValuePair<long, Aabb> change in _changes)
            {
                if (bounds.Intersects(change.Value)) return true;
            }

            return false;
        }

        for (int x = cubes.First.X; x <= cubes.Last.X; x++)
        {
            for (int y = cubes.First.Y; y <= cubes.Last.Y; y++)
            {
                for (int z = cubes.First.Z; z <= cubes.Last.Z; z++)
                {
                    if (_changes.TryGetValue(CubeKey(x, y, z), out Aabb change) && bounds.Intersects(in change)) return true;
                }
            }
        }

        return false;
    }

    private void Disturb(int i)
    {
        Wake(i);
        _disturbed[i] = true;
        _disturbedCount++;
    }

    /// <summary>
    /// Wakes the sleepers that touch a disturbed body, and those that touch these: a stack must not hang in the air when its
    /// lowest body falls. Goes through bodies that move only, since the others still hold what lies on them.
    /// </summary>
    /// <param name="pairs">Sorted pairs of bodies whose bounds, widened by <see cref="WakeReach"/>, share a cell.</param>
    private void SpreadWake(ReadOnlySpan<long> pairs)
    {
        bool found = true;
        while (found && _sleepingCount > 0)
        {
            found = false;
            foreach (long key in pairs)
            {
                int lo = (int)(key >> 32);
                int hi = (int)(key & 0xFFFFFFFFL);
                if (_disturbed[lo] == _disturbed[hi]) continue;
                int sleeper = _disturbed[lo] ? hi : lo;
                if (!_sleeping[sleeper] || (_layer[lo] & _mask[hi]) == 0 || (_layer[hi] & _mask[lo]) == 0) continue;
                if (!BodyBounds(lo).Expand(WakeReach).Intersects(BodyBounds(hi).Expand(WakeReach))) continue;
                Disturb(sleeper);
                found = true;
            }
        }

        Array.Clear(_disturbed, 0, _used);
        _disturbedCount = 0;
    }
}
