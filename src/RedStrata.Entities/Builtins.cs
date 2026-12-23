namespace RedStrata.Entities;

/// <summary>Built-in tag: entity is frozen. Excluded from queries unless <see cref="QueryBuilder.IncludeFrozen"/> is called.</summary>
public struct Frozen { }

/// <summary>Built-in tag: entity is disabled. Excluded from queries unless <see cref="QueryBuilder.IncludeDisabled"/> is called.</summary>
public struct Disabled { }

/// <summary>Save identity of an entity. The world keeps a unique map from value to entity.</summary>
public struct PersistentId
{
    /// <summary>Identity value.</summary>
    public ulong Value;

    /// <summary>Creates an identity.</summary>
    public PersistentId(ulong value) => Value = value;
}

/// <summary>Network identity of an entity. The world keeps a unique map from value to entity.</summary>
public struct NetId
{
    /// <summary>Identity value.</summary>
    public uint Value;

    /// <summary>Creates a network identity.</summary>
    public NetId(uint value) => Value = value;
}
