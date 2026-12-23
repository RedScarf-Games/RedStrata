using System;
using System.Collections.Generic;
using RedStrata.Core.Determinism;

namespace RedStrata.World;

/// <summary>Content-agnostic material identifier. Zero is always air.</summary>
public readonly record struct MaterialId(ushort Value)
{
    public static readonly MaterialId Air = default;
    public bool IsAir => Value == 0;
    public override string ToString() => "Material#" + Value;
}

/// <summary>Content-agnostic block state identifier. Zero means "no block" (the block layer is empty there).</summary>
public readonly record struct BlockStateId(ushort Value)
{
    public static readonly BlockStateId None = default;
    public bool IsNone => Value == 0;
    public override string ToString() => "BlockState#" + Value;
}

[Flags]
public enum MaterialFlags : byte
{
    None = 0,
    /// <summary>Blocks ray queries and counts as a solid for gameplay.</summary>
    Solid = 1,
    /// <summary>Hides neighbouring faces in meshing.</summary>
    Opaque = 2,
    /// <summary>Lives in the fluid layer.</summary>
    Fluid = 4,
    /// <summary>Emits collision boxes.</summary>
    Collision = 8,
    /// <summary>
    /// Land whose open top may lie at any 1/256 m inside its cell (<see cref="TerrainSpan.Fill"/>). Without the flag every cell of
    /// the material is full. A surface mesher draws such land instead of cubes.
    /// </summary>
    Layered = 16,
    /// <summary>
    /// Layered land whose tops join into slopes instead of steps; needs <see cref="Layered"/> as well. The rule is <see cref="Voxels.SmoothLand"/>.
    /// It says how the stored heights are read and is not stored itself: turning it on or off changes no save. Server and client
    /// must agree on it, because bodies walk on the slopes. <see cref="MaterialRegistry.ContentHash"/> holds the flags.
    /// </summary>
    Smooth = 32,
}

public readonly record struct MaterialDef(string Key, MaterialFlags Flags);

/// <summary>
/// Maps content keys to dense ids. Register everything at startup, then Freeze. Ids are assigned in
/// registration order, so the same registration order gives the same ids on every platform.
/// </summary>
public sealed class MaterialRegistry
{
    public const int MaxMaterials = ushort.MaxValue + 1;
    public const int MaxBlockStates = ushort.MaxValue + 1;

    private readonly List<MaterialDef> _materials = new();
    private readonly Dictionary<string, MaterialId> _materialIds = new(StringComparer.Ordinal);
    private readonly List<MaterialId> _blockMaterials = new();
    private readonly List<string> _blockKeys = new();
    private readonly Dictionary<string, BlockStateId> _blockIds = new(StringComparer.Ordinal);
    private bool _frozen;
    private int _firstMissingMaterial = int.MaxValue;
    private int _firstMissingBlock = int.MaxValue;

    public MaterialRegistry()
    {
        _materials.Add(new MaterialDef("air", MaterialFlags.None));
        _materialIds.Add("air", MaterialId.Air);
        _blockMaterials.Add(MaterialId.Air);
        _blockKeys.Add("none");
    }

    public int MaterialCount => _materials.Count;
    public int BlockStateCount => _blockMaterials.Count;
    public bool IsFrozen => _frozen;

    public void Freeze() => _frozen = true;

    /// <summary>True when a material is <see cref="MaterialFlags.Layered"/>. Spares worlds of full blocks the lookup for each cell.</summary>
    internal bool HasLayered { get; private set; }

    /// <summary>True when a material is <see cref="MaterialFlags.Smooth"/>. Without one nobody needs <see cref="Voxels.SmoothLand"/>.</summary>
    public bool HasSmooth { get; private set; }

    /// <summary>
    /// True in the registry of an opened world when it holds placeholders: content that is stored in the world, but whose key the
    /// game no longer registers. Their ids lie above those of the game.
    /// </summary>
    public bool HasMissing => _firstMissingMaterial != int.MaxValue;

    /// <summary>True for the placeholder of a removed material.</summary>
    public bool IsMissing(MaterialId id) => id.Value >= _firstMissingMaterial;

    /// <summary>True for the placeholder of a removed block state.</summary>
    public bool IsMissing(BlockStateId id) => id.Value >= _firstMissingBlock;

    /// <summary>
    /// A number for all that the registry says: the ids, keys and flags of the materials, and the ids, keys and materials of the
    /// block states, without placeholders. It is the same on every platform. A server and a client compare it by themselves when a
    /// session starts. It is not stored in a world, where materials may change between two starts.
    /// </summary>
    public ulong ContentHash()
    {
        int materials = Math.Min(_materials.Count, _firstMissingMaterial);
        int blocks = Math.Min(_blockKeys.Count, _firstMissingBlock);
        ulong hash = Hash64.Mix((ulong)materials, blocks);
        for (int i = 0; i < materials; i++)
        {
            hash = Hash64.Mix(hash ^ Hash64.Of(_materials[i].Key), (long)_materials[i].Flags);
        }

        for (int i = 0; i < blocks; i++)
        {
            hash = Hash64.Mix(hash ^ Hash64.Of(_blockKeys[i]), _blockMaterials[i].Value);
        }

        return hash;
    }

    /// <summary>Keys of all placeholders: materials, then block states.</summary>
    public IReadOnlyList<string> MissingKeys()
    {
        var keys = new List<string>();
        for (int i = _firstMissingMaterial; i < _materials.Count; i++) keys.Add(_materials[i].Key);
        for (int i = _firstMissingBlock; i < _blockKeys.Count; i++) keys.Add(_blockKeys[i]);
        return keys;
    }

    /// <summary>
    /// A frozen copy with placeholders behind the existing entries. They have the flags they were stored with, and their keys are
    /// not found by <see cref="TryGetMaterial"/> and <see cref="TryGetBlockState"/>, so nobody builds with them.
    /// </summary>
    internal MaterialRegistry WithMissing(List<MaterialDef> materials, List<(string Key, MaterialId Material)> blocks)
    {
        var copy = new MaterialRegistry();
        copy._materials.Clear();
        copy._materials.AddRange(_materials);
        copy._materials.AddRange(materials);
        foreach ((string key, MaterialId id) in _materialIds) copy._materialIds[key] = id;
        copy._blockKeys.Clear();
        copy._blockKeys.AddRange(_blockKeys);
        copy._blockMaterials.Clear();
        copy._blockMaterials.AddRange(_blockMaterials);
        foreach ((string key, BlockStateId id) in _blockIds) copy._blockIds[key] = id;
        foreach ((string key, MaterialId material) in blocks)
        {
            copy._blockKeys.Add(key);
            copy._blockMaterials.Add(material);
        }

        copy.HasLayered = HasLayered || materials.Exists(m => (m.Flags & MaterialFlags.Layered) != 0);
        copy.HasSmooth = HasSmooth;
        copy._firstMissingMaterial = _materials.Count;
        copy._firstMissingBlock = _blockKeys.Count;
        copy._frozen = true;
        return copy;
    }

    public MaterialId RegisterMaterial(string key, MaterialFlags flags)
    {
        CheckMutable(key);
        if (_materialIds.ContainsKey(key)) throw new ArgumentException("Duplicate material key: " + key);
        if (_materials.Count >= MaxMaterials) throw new InvalidOperationException("Too many materials.");
        if ((flags & (MaterialFlags.Smooth | MaterialFlags.Layered)) == MaterialFlags.Smooth)
        {
            throw new ArgumentException("A smooth material must be layered as well: " + key, nameof(flags));
        }

        var id = new MaterialId((ushort)_materials.Count);
        _materials.Add(new MaterialDef(key, flags));
        HasLayered |= (flags & MaterialFlags.Layered) != 0;
        HasSmooth |= (flags & MaterialFlags.Smooth) != 0;
        _materialIds.Add(key, id);
        return id;
    }

    public BlockStateId RegisterBlockState(string key, MaterialId material)
    {
        CheckMutable(key);
        if (_blockIds.ContainsKey(key) || key == _blockKeys[0]) throw new ArgumentException("Duplicate block state key: " + key);
        if (!Contains(material)) throw new ArgumentException("Unknown material for block state " + key);
        if (_blockMaterials.Count >= MaxBlockStates) throw new InvalidOperationException("Too many block states.");
        var id = new BlockStateId((ushort)_blockMaterials.Count);
        _blockMaterials.Add(material);
        _blockKeys.Add(key);
        _blockIds.Add(key, id);
        return id;
    }

    public bool TryGetMaterial(string key, out MaterialId id) => _materialIds.TryGetValue(key, out id);
    public bool TryGetBlockState(string key, out BlockStateId id) => _blockIds.TryGetValue(key, out id);

    public bool Contains(MaterialId id) => id.Value < _materials.Count;

    public MaterialDef Material(MaterialId id) => _materials[id.Value];
    public string BlockStateKey(BlockStateId id) => _blockKeys[id.Value];

    /// <summary>Material a block state is made of. Block state zero maps to air.</summary>
    public MaterialId BlockMaterial(BlockStateId id) => _blockMaterials[id.Value];

    public bool IsSolid(MaterialId id) => (_materials[id.Value].Flags & MaterialFlags.Solid) != 0;
    public bool IsOpaque(MaterialId id) => (_materials[id.Value].Flags & MaterialFlags.Opaque) != 0;
    public bool IsFluid(MaterialId id) => (_materials[id.Value].Flags & MaterialFlags.Fluid) != 0;

    /// <summary>True when a top cell of the material can be partly filled. False for an id that is not registered.</summary>
    public bool IsLayered(MaterialId id) => HasLayered && id.Value < _materials.Count && (_materials[id.Value].Flags & MaterialFlags.Layered) != 0;

    /// <summary>True when land of the material joins into slopes. False for an id that is not registered.</summary>
    public bool IsSmooth(MaterialId id) => HasSmooth && id.Value < _materials.Count && (_materials[id.Value].Flags & MaterialFlags.Smooth) != 0;
    public bool HasCollision(MaterialId id) => (_materials[id.Value].Flags & MaterialFlags.Collision) != 0;

    private void CheckMutable(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        if (_frozen) throw new InvalidOperationException("Registry is frozen; cannot register " + key);
    }
}
