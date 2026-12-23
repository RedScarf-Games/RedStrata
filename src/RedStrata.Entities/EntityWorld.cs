using System;
using System.Collections.Generic;

namespace RedStrata.Entities;

/// <summary>
/// Container for entities, components, archetypes, queries and resources. Not thread-safe.
/// Several worlds may coexist in one process.
/// </summary>
public sealed partial class EntityWorld
{
    private readonly List<Archetype> _archetypes = new();
    private readonly Dictionary<int[], Archetype> _archetypeByTypes = new(TypeSetComparer.Instance);
    private readonly List<int> _freeSlots = new();
    private readonly ResourceStore _resources = new();
    private readonly QueryCache _queryCache = new();

    internal QueryCache QueryCache => _queryCache;
    private int[] _generation = new int[64];
    private Chunk?[] _chunkOf = new Chunk?[64];
    private int[] _rowOf = new int[64];
    private Archetype?[] _archOf = new Archetype?[64];
    private int[] _sizeByType = new int[16];
    // Process-independent per-type key (hash of the type's full name). Used for state hashing instead of TypeIndex.
    private ulong[] _keyByType = new ulong[16];
    private int _slotCount = 1; // slot 0 is reserved for Entity.Null
    private long _version;

    /// <summary>Creates an empty world.</summary>
    public EntityWorld()
    {
        Archetype empty = new Archetype(0, Array.Empty<int>(), Array.Empty<int>());
        _archetypes.Add(empty);
        _archetypeByTypes[empty.Types] = empty;
    }

    /// <summary>Current change version. Writes are stamped with it.</summary>
    public long Version => _version;

    /// <summary>Advances the change version and returns the new value.</summary>
    public long AdvanceVersion() => ++_version;

    /// <summary>Number of live entities.</summary>
    public int EntityCount => _slotCount - 1 - _freeSlots.Count;

    /// <summary>Archetypes in creation order. Internal consumers use this for query matching.</summary>
    internal List<Archetype> Archetypes => _archetypes;

    /// <summary>True when the handle refers to a live entity of this world.</summary>
    public bool IsAlive(Entity e) =>
        e.Index > 0 && e.Index < _slotCount && _archOf[e.Index] is not null && _generation[e.Index] == e.Generation;

    /// <summary>Creates an entity with no components.</summary>
    public Entity Create()
    {
        Entity e = AllocateEntity();
        Archetype empty = _archetypes[0];
        Chunk c = AllocRow(empty, out int row);
        c.Entities[row] = e;
        Bind(e, empty, c, row);
        return e;
    }

    /// <summary>Creates an entity from a prototype, adding each of its components in order.</summary>
    public Entity Spawn(EntityPrototype prototype)
    {
        Entity e = Create();
        for (int i = 0; i < prototype.Count; i++)
        {
            AddRaw(e, prototype.TypeAt(i), prototype.KeyAt(i), prototype.BytesAt(i));
        }
        return e;
    }

    /// <summary>Destroys an entity. Returns false when the handle is not alive. Its slot is reused with a new generation.</summary>
    public bool Destroy(Entity e)
    {
        if (!IsAlive(e))
        {
            return false;
        }
        ForgetIdsFor(e, TypeIndex<PersistentId>.Value);
        ForgetIdsFor(e, TypeIndex<NetId>.Value);
        RemoveRow(e);
        _generation[e.Index]++;
        _freeSlots.Add(e.Index);
        return true;
    }

    /// <summary>Stores or replaces the per-world singleton of type <typeparamref name="T"/>.</summary>
    public void Set<T>(T value) => _resources.Set(value);

    /// <summary>Reference to the per-world singleton. Throws when absent.</summary>
    public ref T Get<T>() => ref _resources.Get<T>();

    /// <summary>Copies the per-world singleton out when present.</summary>
    public bool TryGet<T>(out T value) => _resources.TryGet(out value);

    /// <summary>Starts a query. Call the With/Without/Write/Read methods, then Build.</summary>
    public QueryBuilder Query() => new QueryBuilder(this);

    private Entity AllocateEntity()
    {
        int idx;
        if (_freeSlots.Count > 0)
        {
            idx = _freeSlots[_freeSlots.Count - 1];
            _freeSlots.RemoveAt(_freeSlots.Count - 1);
        }
        else
        {
            idx = _slotCount++;
            if (idx >= _generation.Length)
            {
                int n = _generation.Length * 2;
                Array.Resize(ref _generation, n);
                Array.Resize(ref _chunkOf, n);
                Array.Resize(ref _rowOf, n);
                Array.Resize(ref _archOf, n);
            }
            _generation[idx] = 1;
        }
        return new Entity(idx, _generation[idx]);
    }
}
