using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;

namespace RedStrata.Physics.Bodies;

public sealed partial class PhysicsWorld
{
    private const int VoxelIterations = 3;
    private const int SolverIterations = 8;
    private const double RestitutionThreshold = 0.5;
    private const double SleepSpeed = 0.05;
    private const double WakeSpeed = 0.2;
    private const double SleepTime = 0.5;
    private const double Slop = 0.01;
    private const double PositionPercent = 0.8;
    private const int PseudoIterations = 4;
    private const double VoxelMargin = 0.05;

    /// <summary>One body-body contact point used by the sequential impulse solver.</summary>
    private struct Contact
    {
        public long Key;
        public int A;
        public int B;
        public Double3 N;
        public double Depth;
        public double EffMass;
        public double Bias;
        public double Restitution;
        public double Friction;
        public double AccN;
        public double AccT;
        public double PseudoBias;
        public double AccP;
    }

    /// <summary>
    /// Advances the world by <paramref name="dt"/> seconds. Use a fixed step for determinism.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">dt is not a positive finite number.</exception>
    public void Step(double dt)
    {
        if (!(dt > 0) || !double.IsFinite(dt)) throw new ArgumentOutOfRangeException(nameof(dt), "Step must be positive and finite.");

        NotifyMovers(dt);
        WakeAtChanges();
        Integrate(dt);
        Array.Clear(_grounded, 0, _used);
        for (int i = 0; i < _used; i++)
        {
            if (_alive[i] && _motion[i] == BodyMotion.Dynamic && !_trigger[i] && !_sleeping[i])
                ResolveVoxel(i, dt);
        }
        BuildContacts();
        SolveContacts(dt);
        // The solver can push a supported body down into the floor; clamp against voxels again.
        for (int i = 0; i < _used; i++)
        {
            if (_alive[i] && _motion[i] == BodyMotion.Dynamic && !_trigger[i] && !_sleeping[i])
                ResolveVoxel(i, dt);
        }
        UpdateSleep(dt);
        UpdateTriggers();
    }

    private void Integrate(double dt)
    {
        Double3 g = Gravity;
        double gLen = g.Length;
        for (int i = 0; i < _used; i++)
        {
            if (!_alive[i]) continue;
            if (_motion[i] == BodyMotion.Kinematic)
            {
                _pos[i] += _vel[i] * dt;
                continue;
            }
            if (_motion[i] != BodyMotion.Dynamic || _sleeping[i]) continue;

            Double3 a = g * _gravityScale[i];
            double dragCoef = 0;
            if (_fluid != null)
            {
                Double3 bottom = new(_pos[i].X, _pos[i].Y - _half[i].Y, _pos[i].Z);
                if (_fluid.Sample(bottom, out FluidSample s))
                {
                    double f = Math.Clamp((s.SurfaceY - bottom.Y) / (2.0 * _half[i].Y), 0.0, 1.0);
                    if (f > 0)
                    {
                        double m = _invMass[i];
                        if (gLen > 0) a += (-g / gLen) * (s.Density * gLen * _volume[i] * f * m);
                        // Drag is applied implicitly below so large FluidDrag*dt stays stable.
                        dragCoef = FluidDrag * s.Density * f * m;
                    }
                }
            }

            Double3 v = (_vel[i] + a * dt) / (1.0 + (_damping[i] + dragCoef) * dt);
            _vel[i] = v;
            _pos[i] += v * dt;
        }
    }

    private void ResolveVoxel(int i, double dt)
    {
        if (ResolveSlope(i, dt)) return;
        Aabb region = BodyBounds(i).Sweep(-(_vel[i] * dt)).Expand(VoxelMargin);
        _scratchBoxes.Clear();
        _collision.CollectBoxes(in region, _scratchBoxes);

        for (int iter = 0; iter < VoxelIterations; iter++)
        {
            foreach (Aabb box in CollectionsMarshal.AsSpan(_scratchBoxes)) PushOut(i, in box);
        }
    }

    private void PushOut(int i, in Aabb box)
    {
        if (!BodyNarrowphase.Collide(BodyShape.Box, box.Center, box.Size * 0.5, _shape[i], _pos[i], _half[i], out Double3 n, out double depth)) return;
        _pos[i] += n * depth;
        Push(i, n);
    }

    /// <summary>What a fixed surface with this normal does to the velocity: bounce and friction.</summary>
    private void Push(int i, Double3 n)
    {
        double e = _restitution[i];
        double mu = _friction[i];
        if (n.Y > 0.5) _grounded[i] = true;
        double vn = Double3.Dot(_vel[i], n);
        if (vn >= 0) return;

        double newVn = (e > 0 && vn < -RestitutionThreshold) ? -e * vn : 0.0;
        Double3 vt = _vel[i] - n * vn;
        double vtLen = vt.Length;
        if (vtLen > 0)
        {
            double reduce = Math.Min(vtLen, mu * (newVn - vn));
            vt *= 1.0 - reduce / vtLen;
        }
        _vel[i] = vt + n * newVn;
    }

    private void BuildContacts()
    {
        _contacts.Clear();
        _pairs.Clear();
        _curOverlaps.Clear();
        _cells.Clear();
        _nodeBody.Clear();
        _nodeNext.Clear();

        // Uniform grid broadphase. Each body is inserted into every cell its bounds touch; bodies
        // already in a cell are paired with the newcomer. Duplicates are removed after sorting.
        double cs = Math.Max(1.0, 2.0 * _maxExtent);
        double reach = _disturbedCount == 0 ? 0 : WakeReach;
        for (int i = 0; i < _used; i++)
        {
            if (!_alive[i]) continue;
            Aabb b = BodyBounds(i).Expand(reach);
            int x0 = MathX.FloorToInt(b.Min.X / cs), x1 = MathX.FloorToInt(b.Max.X / cs);
            int y0 = MathX.FloorToInt(b.Min.Y / cs), y1 = MathX.FloorToInt(b.Max.Y / cs);
            int z0 = MathX.FloorToInt(b.Min.Z / cs), z1 = MathX.FloorToInt(b.Max.Z / cs);
            for (int x = x0; x <= x1; x++)
            for (int y = y0; y <= y1; y++)
            for (int z = z0; z <= z1; z++)
            {
                var cell = (x, y, z);
                int head = _cells.TryGetValue(cell, out int h) ? h : -1;
                for (int n = head; n != -1; n = _nodeNext[n])
                {
                    int other = _nodeBody[n];
                    long lo = other < i ? other : i;
                    long hi = other < i ? i : other;
                    _pairs.Add((lo << 32) | hi);
                }
                _cells[cell] = _nodeBody.Count;
                _nodeBody.Add(i);
                _nodeNext.Add(head);
            }
        }

        Span<long> keys = CollectionsMarshal.AsSpan(_pairs);
        keys.Sort();
        if (_disturbedCount > 0) SpreadWake(keys);

        long prevKey = -1;
        for (int k = 0; k < keys.Length; k++)
        {
            long key = keys[k];
            if (key == prevKey) continue;
            prevKey = key;

            int lo = (int)(key >> 32);
            int hi = (int)(key & 0xFFFFFFFFL);
            bool tLo = _trigger[lo], tHi = _trigger[hi];
            if (tLo && tHi) continue;
            if (_motion[lo] == BodyMotion.Static && _motion[hi] == BodyMotion.Static) continue;
            if ((_layer[lo] & _mask[hi]) == 0 || (_layer[hi] & _mask[lo]) == 0) continue;

            bool awakeLo = _motion[lo] == BodyMotion.Dynamic && !_sleeping[lo];
            bool awakeHi = _motion[hi] == BodyMotion.Dynamic && !_sleeping[hi];
            if (!tLo && !tHi && !awakeLo && !awakeHi) continue;

            if (!BodyNarrowphase.Collide(_shape[lo], _pos[lo], _half[lo], _shape[hi], _pos[hi], _half[hi],
                    out Double3 n, out double depth))
                continue;

            if (tLo || tHi)
            {
                _curOverlaps.Add(key);
                continue;
            }

            double invSum = _invMass[lo] + _invMass[hi];
            if (invSum <= 0) continue;

            // Wake a sleeping body only when an awake partner is moving toward it at WakeSpeed or faster.
            // Separating bounces from a resting neighbour must not reset the sleeper's countdown.
            if (_sleeping[lo] && awakeHi && ApproachSpeed(hi, lo) >= WakeSpeed) Wake(lo);
            if (_sleeping[hi] && awakeLo && ApproachSpeed(lo, hi) >= WakeSpeed) Wake(hi);

            _contacts.Add(new Contact
            {
                Key = key,
                A = lo,
                B = hi,
                N = n,
                Depth = depth,
                EffMass = 1.0 / invSum,
                Restitution = Math.Max(_restitution[lo], _restitution[hi]),
                Friction = Math.Sqrt(_friction[lo] * _friction[hi]),
            });
        }
    }

    private readonly List<Contact> _prevContacts = new();

    private void SolveContacts(double dt)
    {
        Span<Contact> contacts = CollectionsMarshal.AsSpan(_contacts);

        for (int k = 0; k < contacts.Length; k++)
        {
            ref Contact c = ref contacts[k];
            double invSum = EffInvMass(c.A) + EffInvMass(c.B);
            c.EffMass = invSum > 0 ? 1.0 / invSum : 0.0;
            double vn0 = Double3.Dot(_vel[c.B] - _vel[c.A], c.N);
            c.Bias = (vn0 < -RestitutionThreshold && c.Restitution > 0) ? -c.Restitution * vn0 : 0.0;
        }

        // Warm start: reuse last step's normal impulse for contacts that persist (both lists are sorted by key).
        int prevIdx = 0;
        for (int k = 0; k < contacts.Length; k++)
        {
            ref Contact c = ref contacts[k];
            while (prevIdx < _prevContacts.Count && _prevContacts[prevIdx].Key < c.Key) prevIdx++;
            if (prevIdx < _prevContacts.Count && _prevContacts[prevIdx].Key == c.Key)
            {
                c.AccN = _prevContacts[prevIdx].AccN;
                if (c.AccN > 0) ApplyPairImpulse(c.A, c.B, c.N * c.AccN);
            }
        }

        for (int iter = 0; iter < SolverIterations; iter++)
        {
            for (int k = 0; k < contacts.Length; k++)
            {
                ref Contact c = ref contacts[k];
                Double3 n = c.N;

                double vn = Double3.Dot(_vel[c.B] - _vel[c.A], n);
                double lambda = (c.Bias - vn) * c.EffMass;
                double newAcc = Math.Max(0.0, c.AccN + lambda);
                double dn = newAcc - c.AccN;
                c.AccN = newAcc;
                ApplyPairImpulse(c.A, c.B, n * dn);

                Double3 rel = _vel[c.B] - _vel[c.A];
                Double3 vt = rel - n * Double3.Dot(rel, n);
                double vtLen = vt.Length;
                if (vtLen > 1e-9)
                {
                    Double3 t = vt / vtLen;
                    double maxF = c.Friction * c.AccN;
                    double newT = Math.Clamp(c.AccT - vtLen * c.EffMass, -maxF, maxF);
                    double dtF = newT - c.AccT;
                    c.AccT = newT;
                    ApplyPairImpulse(c.A, c.B, t * dtF);
                }
            }
        }

        // Split impulse: penetration is resolved with pseudo-velocities that move positions only.
        // They are discarded afterwards, so real velocities (and the sleep check) never see them.
        _prevContacts.Clear();
        _prevContacts.AddRange(_contacts);

        Array.Clear(_pseudoVel, 0, _used);
        for (int k = 0; k < contacts.Length; k++)
        {
            ref Contact c = ref contacts[k];
            double pen = c.Depth - Slop;
            c.PseudoBias = pen > 0 ? PositionPercent * pen / dt : 0.0;
            c.AccP = 0.0;
        }

        for (int iter = 0; iter < PseudoIterations; iter++)
        {
            for (int k = 0; k < contacts.Length; k++)
            {
                ref Contact c = ref contacts[k];
                Double3 n = c.N;
                double vpn = Double3.Dot(_pseudoVel[c.B] - _pseudoVel[c.A], n);
                double lambda = (c.PseudoBias - vpn) * c.EffMass;
                double newAcc = Math.Max(0.0, c.AccP + lambda);
                double dp = newAcc - c.AccP;
                c.AccP = newAcc;
                _pseudoVel[c.A] -= n * (dp * EffInvMass(c.A));
                _pseudoVel[c.B] += n * (dp * EffInvMass(c.B));
            }
        }

        for (int i = 0; i < _used; i++)
            _pos[i] += _pseudoVel[i] * dt;
    }

    private void ApplyPairImpulse(int a, int b, Double3 p)
    {
        _vel[a] -= p * EffInvMass(a);
        _vel[b] += p * EffInvMass(b);
    }

    /// <summary>Inverse mass as seen by the contact solver: voxel-supported bodies act as immovable.</summary>
    // Sleeping bodies act as immovable for the solver, so impulses never leak into their velocity.
    private double EffInvMass(int i) => _grounded[i] || _sleeping[i] ? 0.0 : _invMass[i];

    private void UpdateSleep(double dt)
    {
        for (int i = 0; i < _used; i++)
        {
            if (!_alive[i] || _motion[i] != BodyMotion.Dynamic || _trigger[i] || _sleeping[i]) continue;
            if (_vel[i].Length < SleepSpeed)
            {
                _sleepTime[i] += dt;
                if (_sleepTime[i] >= SleepTime)
                {
                    _sleeping[i] = true;
                    _sleepingCount++;
                    _vel[i] = Double3.Zero;
                }
            }
            else
            {
                _sleepTime[i] = 0;
            }
        }
    }

    private void UpdateTriggers()
    {
        // Both lists are sorted by pair key, so a two-pointer merge yields exits (prev only) and enters (cur only).
        int p = 0, c = 0;
        while (p < _prevOverlaps.Count || c < _curOverlaps.Count)
        {
            long kp = p < _prevOverlaps.Count ? _prevOverlaps[p] : long.MaxValue;
            long kc = c < _curOverlaps.Count ? _curOverlaps[c] : long.MaxValue;
            if (kp == kc)
            {
                p++;
                c++;
            }
            else if (kp < kc)
            {
                EmitTriggerEvent(kp, false);
                p++;
            }
            else
            {
                EmitTriggerEvent(kc, true);
                c++;
            }
        }

        List<long> tmp = _prevOverlaps;
        _prevOverlaps = _curOverlaps;
        _curOverlaps = tmp;
    }

    private void EmitTriggerEvent(long key, bool entered)
    {
        int lo = (int)(key >> 32);
        int hi = (int)(key & 0xFFFFFFFFL);
        int trig = _trigger[lo] ? lo : hi;
        int other = trig == lo ? hi : lo;
        _events.Add(new TriggerEvent(Handle(trig), Handle(other), entered));
    }

    /// <summary>Speed at which <paramref name="mover"/> approaches <paramref name="target"/> (positive = closing).</summary>
    private double ApproachSpeed(int mover, int target)
    {
        Double3 d = _pos[target] - _pos[mover];
        double len = d.Length;
        if (len <= 0) return 0.0;
        return Double3.Dot(_vel[mover], d) / len;
    }
}
