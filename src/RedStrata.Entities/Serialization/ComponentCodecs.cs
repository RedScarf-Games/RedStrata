using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.Core.Determinism;
using RedStrata.Core.Serialization;

namespace RedStrata.Entities.Serialization;

// Shared contract for persistence (Hosting) and replication (Replication). Settled by the
// primary agent; consumers do not change these signatures without coordination.

/// <summary>How a component participates in persistence and replication.</summary>
[Flags]
public enum ComponentCodecFlags : byte
{
    /// <summary>Neither saved nor replicated.</summary>
    None = 0,
    /// <summary>Saved with the entity (requires a <see cref="PersistentId"/> on the entity).</summary>
    Persistent = 1,
    /// <summary>Replicated to every client that has the entity in interest.</summary>
    Replicated = 2,
    /// <summary>Replicated only to the owning client (combine with <see cref="Replicated"/>).</summary>
    OwnerOnly = 4,
}

/// <summary>Writes one component value. Must be deterministic and versioned by the codec.</summary>
public delegate void ComponentWriter<T>(in T value, ByteWriter writer) where T : unmanaged;

/// <summary>Reads one component value encoded with <paramref name="version"/> (older versions must be accepted).</summary>
public delegate T ComponentReader<T>(ref ByteReader reader, ushort version) where T : unmanaged;

/// <summary>Non-generic view of a component codec, used to iterate all codecs of a world.</summary>
public interface IComponentCodec
{
    /// <summary>Stable namespaced name, e.g. "core:position". Never derived from CLR type names.</summary>
    string Name { get; }
    /// <summary>Current encoding version.</summary>
    ushort Version { get; }
    /// <summary>Participation flags.</summary>
    ComponentCodecFlags Flags { get; }
    /// <summary>True when the entity has the component.</summary>
    bool Has(EntityWorld world, Entity entity);
    /// <summary>Writes the entity's component value. Caller ensures <see cref="Has"/>.</summary>
    void Write(EntityWorld world, Entity entity, ByteWriter writer);
    /// <summary>Reads a value and adds or overwrites the component on the entity. Throws <see cref="WireFormatException"/> on bad data.</summary>
    /// <remarks>
    /// Must depend on nothing but the bytes: the entity may be empty, may live in a world of its own that only serves to check
    /// a player record, and its other components may come later. An exception means that the bytes are damaged. Link
    /// components to each other in a system or after the spawn instead.
    /// </remarks>
    void Read(EntityWorld world, Entity entity, ref ByteReader reader, ushort version);
    /// <summary>Removes the component from the entity if present.</summary>
    void Remove(EntityWorld world, Entity entity);
}

/// <summary>Codec for one unmanaged component type. No reflection: writer and reader are explicit.</summary>
public sealed class ComponentCodec<T> : IComponentCodec where T : unmanaged
{
    private readonly ComponentWriter<T> _writer;
    private readonly ComponentReader<T> _reader;

    /// <summary>Creates a codec with explicit encoding functions.</summary>
    public ComponentCodec(string name, ushort version, ComponentCodecFlags flags, ComponentWriter<T> writer, ComponentReader<T> reader)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(reader);
        Name = name;
        Version = version;
        Flags = flags;
        _writer = writer;
        _reader = reader;
    }

    /// <summary>
    /// Codec that copies the struct's raw bytes. Only for plain structs of primitive fields with a
    /// stable layout; all engine targets are little-endian. Bump <paramref name="version"/> when the layout changes and give
    /// <paramref name="readOlder"/>, which reads the older versions. Without it stored data of another version is refused.
    /// </summary>
    public static ComponentCodec<T> Blittable(string name, ushort version, ComponentCodecFlags flags, ComponentReader<T>? readOlder = null) =>
        new(name, version, flags, WriteRaw, (ref ByteReader reader, ushort stored) =>
            stored == version ? ReadRaw(ref reader)
            : readOlder is not null ? readOlder(ref reader, stored)
            : throw new WireFormatException($"Component '{name}' version {version} cannot read version {stored}."));

    /// <inheritdoc/>
    public string Name { get; }
    /// <inheritdoc/>
    public ushort Version { get; }
    /// <inheritdoc/>
    public ComponentCodecFlags Flags { get; }

    /// <inheritdoc/>
    public bool Has(EntityWorld world, Entity entity) => world.Has<T>(entity);

    /// <inheritdoc/>
    public void Write(EntityWorld world, Entity entity, ByteWriter writer) => _writer(in world.Get<T>(entity), writer);

    /// <inheritdoc/>
    public void Read(EntityWorld world, Entity entity, ref ByteReader reader, ushort version)
    {
        if (version > Version) throw new WireFormatException($"Component '{Name}' version {version} is newer than {Version}.");
        T value = _reader(ref reader, version);
        if (world.Has<T>(entity)) world.Set(entity, in value);
        else world.Add(entity, in value);
    }

    /// <inheritdoc/>
    public void Remove(EntityWorld world, Entity entity)
    {
        if (world.Has<T>(entity)) world.Remove<T>(entity);
    }

    private static void WriteRaw(in T value, ByteWriter writer) =>
        writer.WriteBytes(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value)));

    private static T ReadRaw(ref ByteReader reader)
    {
        T value = default;
        Span<byte> dst = MemoryMarshal.AsBytes(new Span<T>(ref value));
        reader.ReadBytes(dst.Length).CopyTo(dst);
        return value;
    }
}

/// <summary>
/// Ordered set of codecs. Register during startup, then <see cref="Freeze"/>; ids are dense indices
/// in ordinal name order, identical on server and client when both register the same names.
/// </summary>
public sealed class ComponentCodecRegistry
{
    private readonly List<IComponentCodec> _codecs = new();
    private readonly Dictionary<string, int> _byName = new(StringComparer.Ordinal);
    private bool _frozen;

    /// <summary>Registers a codec. Throws on duplicate names or after <see cref="Freeze"/>.</summary>
    public void Register(IComponentCodec codec)
    {
        ArgumentNullException.ThrowIfNull(codec);
        if (_frozen) throw new InvalidOperationException("Registry is frozen.");
        if (_byName.ContainsKey(codec.Name)) throw new ArgumentException($"Duplicate component codec '{codec.Name}'.");
        _byName.Add(codec.Name, -1);
        _codecs.Add(codec);
    }

    /// <summary>Sorts codecs by ordinal name, assigns ids and computes <see cref="SchemaHash"/>.</summary>
    public void Freeze()
    {
        if (_frozen) return;
        _codecs.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        ulong hash = Hash64.Golden;
        for (int i = 0; i < _codecs.Count; i++)
        {
            IComponentCodec c = _codecs[i];
            _byName[c.Name] = i;
            hash = Hash64.Mix(Hash64.Mix(hash, (long)Hash64.Of(c.Name)), ((long)c.Version << 8) | (byte)c.Flags);
        }
        SchemaHash = hash;
        _frozen = true;
    }

    /// <summary>True after <see cref="Freeze"/>.</summary>
    public bool IsFrozen => _frozen;
    /// <summary>Number of codecs.</summary>
    public int Count => _codecs.Count;
    /// <summary>Hash of names, versions and flags; peers compare it during the game handshake.</summary>
    public ulong SchemaHash { get; private set; }

    /// <summary>Codec by dense id (valid after <see cref="Freeze"/>).</summary>
    public IComponentCodec this[int id] => _codecs[id];

    /// <summary>Looks up a codec id by name (valid after <see cref="Freeze"/>).</summary>
    public bool TryGetId(string name, out int id)
    {
        if (_frozen && _byName.TryGetValue(name, out id)) return true;
        id = -1;
        return false;
    }
}
