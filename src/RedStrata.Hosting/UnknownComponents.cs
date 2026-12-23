using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.Entities;

namespace RedStrata.Hosting;

/// <summary>Stored data of one component that the game has no codec for.</summary>
/// <param name="Name">Name of the codec that wrote it.</param>
/// <param name="Version">Version of that codec.</param>
/// <param name="Data">The bytes as they were stored. Do not change them.</param>
public readonly record struct UnknownComponent(string Name, ushort Version, byte[] Data);

/// <summary>
/// Keeps the stored data of components that no codec knows with their entities, so that it is written back when the entity is
/// saved, wherever it is then. The data is read again once the game registers the codec. Not thread-safe.
/// </summary>
public sealed class UnknownComponents
{
    private readonly EntityWorld _world;
    private readonly Dictionary<Entity, List<UnknownComponent>> _kept = new();
    private int _sweepAt = 256;

    /// <summary>Creates an empty store for the entities of one world.</summary>
    public UnknownComponents(EntityWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        _world = world;
    }

    /// <summary>Keeps one component with a living entity. An earlier one of the same name is replaced.</summary>
    public void Keep(Entity entity, UnknownComponent component)
    {
        if (!_kept.TryGetValue(entity, out List<UnknownComponent>? list))
        {
            RemoveDead();
            list = new List<UnknownComponent>();
            _kept.Add(entity, list);
        }

        // Ordered by name, as codecs are, so that the same content gives the same bytes.
        int at = 0;
        while (at < list.Count && string.CompareOrdinal(list[at].Name, component.Name) < 0) at++;
        if (at < list.Count && list[at].Name == component.Name) list[at] = component;
        else list.Insert(at, component);
    }

    /// <summary>What is kept with an entity, in ordinal order of the names. Valid until the next <see cref="Keep"/>.</summary>
    public ReadOnlySpan<UnknownComponent> Of(Entity entity) =>
        _kept.TryGetValue(entity, out List<UnknownComponent>? list) ? CollectionsMarshal.AsSpan(list) : default;

    /// <summary>Nothing reports a destroyed entity, so the entries of dead ones go whenever the number has doubled.</summary>
    private void RemoveDead()
    {
        if (_kept.Count < _sweepAt) return;
        foreach (Entity entity in _kept.Keys)
        {
            if (!_world.IsAlive(entity)) _kept.Remove(entity);
        }

        _sweepAt = Math.Max(256, _kept.Count * 2);
    }
}
