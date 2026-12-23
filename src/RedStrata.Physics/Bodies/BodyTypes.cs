using System;
using RedStrata.Core.Mathematics;

namespace RedStrata.Physics.Bodies;

/// <summary>Stable reference to a body. A handle becomes invalid when its body is destroyed.</summary>
public readonly struct BodyHandle : IEquatable<BodyHandle>
{
    /// <summary>Slot index inside the world.</summary>
    public readonly int Index;

    /// <summary>Generation of the slot when the body was created. Zero means "no body".</summary>
    public readonly int Generation;

    public BodyHandle(int index, int generation)
    {
        Index = index;
        Generation = generation;
    }

    /// <summary>False for the default handle. A handle may still be stale; use <see cref="PhysicsWorld.IsValid"/>.</summary>
    public bool IsValid => Generation != 0;

    public bool Equals(BodyHandle other) => Index == other.Index && Generation == other.Generation;
    public override bool Equals(object? obj) => obj is BodyHandle h && Equals(h);
    public override int GetHashCode() => HashCode.Combine(Index, Generation);
    public static bool operator ==(BodyHandle a, BodyHandle b) => a.Equals(b);
    public static bool operator !=(BodyHandle a, BodyHandle b) => !a.Equals(b);
    public override string ToString() => $"Body({Index}#{Generation})";
}

/// <summary>Collision shape. Boxes are axis-aligned in world space (no rotation in v1).</summary>
public enum BodyShape : byte
{
    Box,
    Sphere,
}

/// <summary>How a body participates in simulation.</summary>
public enum BodyMotion : byte
{
    /// <summary>Integrated by gravity, forces and contacts. Can sleep. Collides with voxels.</summary>
    Dynamic,

    /// <summary>Moved only by its velocity. Infinite mass to other bodies. Does not collide with voxels.</summary>
    Kinematic,

    /// <summary>Never moves. Infinite mass.</summary>
    Static,
}

/// <summary>Description used to create a body. Defaults give a unit-mass, 1 m cube dynamic body.</summary>
public struct BodyDesc
{
    /// <summary>Creates a description with all defaults.</summary>
    public BodyDesc()
    {
    }

    public BodyShape Shape { get; init; } = BodyShape.Box;

    /// <summary>Half extents for boxes.</summary>
    public Double3 HalfExtents { get; init; } = new(0.5, 0.5, 0.5);

    /// <summary>Radius for spheres.</summary>
    public double Radius { get; init; } = 0.5;

    public BodyMotion Motion { get; init; } = BodyMotion.Dynamic;

    /// <summary>Mass in kilograms. Used by dynamic bodies only.</summary>
    public double Mass { get; init; } = 1.0;

    /// <summary>Bounce factor in [0, 1].</summary>
    public double Restitution { get; init; } = 0.0;

    /// <summary>Coulomb friction coefficient, mixed as a geometric mean between bodies, multiplied with voxels.</summary>
    public double Friction { get; init; } = 0.5;

    /// <summary>Per-second linear velocity damping applied as v /= (1 + damping * dt).</summary>
    public double LinearDamping { get; init; } = 0.0;

    /// <summary>Multiplier on world gravity.</summary>
    public double GravityScale { get; init; } = 1.0;

    /// <summary>Triggers generate enter/exit events and have no collision response.</summary>
    public bool IsTrigger { get; init; } = false;

    /// <summary>Layer bits this body belongs to.</summary>
    public uint Layer { get; init; } = 1u;

    /// <summary>Layer bits this body interacts with. Both directions must match.</summary>
    public uint Mask { get; init; } = uint.MaxValue;

    /// <summary>Opaque user value returned by events and queries.</summary>
    public ulong UserData { get; init; } = 0UL;

    public Double3 Position { get; init; } = Double3.Zero;
    public Double3 Velocity { get; init; } = Double3.Zero;
}

/// <summary>Trigger enter or exit notification, drained once per step.</summary>
public readonly struct TriggerEvent
{
    public readonly BodyHandle Trigger;
    public readonly BodyHandle Other;
    public readonly bool Entered;

    public TriggerEvent(BodyHandle trigger, BodyHandle other, bool entered)
    {
        Trigger = trigger;
        Other = other;
        Entered = entered;
    }
}

/// <summary>Nearest body hit by <see cref="PhysicsWorld.RaycastBodies"/>.</summary>
public readonly struct BodyHit
{
    public readonly BodyHandle Body;
    public readonly double Distance;
    public readonly Double3 Point;
    public readonly Double3 Normal;

    public BodyHit(BodyHandle body, double distance, Double3 point, Double3 normal)
    {
        Body = body;
        Distance = distance;
        Point = point;
        Normal = normal;
    }
}
