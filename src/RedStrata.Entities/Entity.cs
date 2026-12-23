namespace RedStrata.Entities;

/// <summary>Session-scoped entity handle: slot index plus generation to detect reuse.</summary>
public readonly struct Entity : System.IEquatable<Entity>
{
    /// <summary>The null entity (index 0 is reserved, generation 0).</summary>
    public static readonly Entity Null = default;

    /// <summary>Slot index in the world entity table.</summary>
    public readonly int Index;

    /// <summary>Generation of the slot when this handle was issued.</summary>
    public readonly int Generation;

    /// <summary>Creates a handle from index and generation.</summary>
    public Entity(int index, int generation)
    {
        Index = index;
        Generation = generation;
    }

    /// <summary>True when this is not the null handle.</summary>
    public bool IsNull => Index == 0 && Generation == 0;

    /// <inheritdoc/>
    public bool Equals(Entity other) => Index == other.Index && Generation == other.Generation;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Entity e && Equals(e);

    /// <inheritdoc/>
    public override int GetHashCode() => (Index * 397) ^ Generation;

    /// <summary>Equality operator.</summary>
    public static bool operator ==(Entity a, Entity b) => a.Equals(b);

    /// <summary>Inequality operator.</summary>
    public static bool operator !=(Entity a, Entity b) => !a.Equals(b);

    /// <inheritdoc/>
    public override string ToString() => $"Entity({Index}v{Generation})";
}
