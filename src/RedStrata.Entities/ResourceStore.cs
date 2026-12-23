using System;
using System.Collections.Generic;

namespace RedStrata.Entities;

/// <summary>Per-world typed singleton store. Works for reference and value types.</summary>
public sealed class ResourceStore
{
    private readonly Dictionary<Type, object> _items = new();

    /// <summary>Stores or replaces the singleton of type <typeparamref name="T"/>.</summary>
    public void Set<T>(T value)
    {
        if (_items.TryGetValue(typeof(T), out object? existing))
        {
            ((Holder<T>)existing).Value = value;
        }
        else
        {
            _items[typeof(T)] = new Holder<T> { Value = value };
        }
    }

    /// <summary>Reference to the stored singleton. Throws when absent.</summary>
    public ref T Get<T>()
    {
        if (!_items.TryGetValue(typeof(T), out object? existing))
        {
            throw new InvalidOperationException($"Resource {typeof(T).Name} is not set.");
        }
        return ref ((Holder<T>)existing).Value;
    }

    /// <summary>Copies the singleton out when present.</summary>
    public bool TryGet<T>(out T value)
    {
        if (_items.TryGetValue(typeof(T), out object? existing))
        {
            value = ((Holder<T>)existing).Value;
            return true;
        }
        value = default!;
        return false;
    }

    /// <summary>True when the singleton is set.</summary>
    public bool Has<T>() => _items.ContainsKey(typeof(T));

    /// <summary>Removes the singleton. Returns false when it was absent.</summary>
    public bool Remove<T>() => _items.Remove(typeof(T));

    private sealed class Holder<T>
    {
        public T Value = default!;
    }
}
