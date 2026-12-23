using System;
using System.Collections.Generic;
using System.Text;
using RedStrata.Core.Serialization;

namespace RedStrata.World.Serialization;

/// <summary>
/// The material and block state keys of a stored world. A stored number is a position in this list. The list only grows, so
/// a number keeps its meaning when the game registers its content in another order, adds some or removes some.
/// </summary>
public sealed class WorldPalette
{
    /// <summary>Longest key in UTF-8 bytes.</summary>
    public const int MaxKeyBytes = 256;

    // Smooth changes only how stored heights are read, so no save knows it.
    private const MaterialFlags NotStored = MaterialFlags.Smooth;

    private readonly List<(string Key, MaterialFlags Flags)> _materials = new();
    private readonly List<(string Key, int Material)> _blocks = new();
    private readonly Dictionary<string, int> _materialIndex = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _blockIndex = new(StringComparer.Ordinal);

    /// <summary>A palette with air and "no block" only.</summary>
    public WorldPalette()
    {
        AddMaterial("air", MaterialFlags.None);
        AddBlock("none", 0);
    }

    /// <summary>Number of materials, air and removed ones included.</summary>
    public int MaterialCount => _materials.Count;

    /// <summary>Number of block states, "none" and removed ones included.</summary>
    public int BlockCount => _blocks.Count;

    /// <summary>Writes the list.</summary>
    public void Write(ByteWriter w)
    {
        ArgumentNullException.ThrowIfNull(w);
        w.WriteVarU32((uint)_materials.Count);
        foreach ((string key, MaterialFlags flags) in _materials)
        {
            w.WriteString(key);
            w.WriteU8((byte)flags);
        }

        w.WriteVarU32((uint)_blocks.Count);
        foreach ((string key, int material) in _blocks)
        {
            w.WriteString(key);
            w.WriteVarU32((uint)material);
        }
    }

    /// <summary>Reads what <see cref="Write"/> wrote.</summary>
    /// <exception cref="WireFormatException">The bytes are malformed.</exception>
    public static WorldPalette Read(ref ByteReader r)
    {
        var palette = new WorldPalette();
        int materials = r.ReadCount(MaterialRegistry.MaxMaterials);
        for (int i = 0; i < materials; i++)
        {
            string key = r.ReadString(MaxKeyBytes);
            MaterialFlags flags = (MaterialFlags)r.ReadU8() & ~NotStored;
            if (i == 0 ? key != "air" : key.Length == 0 || !palette.AddMaterial(key, flags))
            {
                throw new WireFormatException("invalid material key in the palette");
            }
        }

        int blocks = r.ReadCount(MaterialRegistry.MaxBlockStates);
        for (int i = 0; i < blocks; i++)
        {
            string key = r.ReadString(MaxKeyBytes);
            uint material = r.ReadVarU32();
            if (material >= (uint)materials || (i == 0 ? key != "none" : key.Length == 0 || !palette.AddBlock(key, (int)material)))
            {
                throw new WireFormatException("invalid block state in the palette");
            }
        }

        if (materials == 0 || blocks == 0) throw new WireFormatException("the palette has no air");
        return palette;
    }

    /// <summary>
    /// Adds the keys of a game to the palette and gives what a world needs to use both together.
    /// </summary>
    /// <param name="game">Registry of the game. It is not changed.</param>
    /// <param name="registry">
    /// <paramref name="game"/>, or a copy with a placeholder for every key that the game no longer has. The ids of the game stay.
    /// </param>
    /// <param name="ids">Translation between stored numbers and the ids of <paramref name="registry"/>.</param>
    /// <returns>True when the palette changed and must be stored with the next save.</returns>
    /// <exception cref="InvalidOperationException">The palette would be too large, or a key is too long.</exception>
    public bool Bind(MaterialRegistry game, out MaterialRegistry registry, out IdTranslation ids)
    {
        ArgumentNullException.ThrowIfNull(game);
        bool changed = false;
        for (int i = 1; i < game.MaterialCount; i++)
        {
            MaterialDef def = game.Material(new MaterialId((ushort)i));
            MaterialFlags flags = def.Flags & ~NotStored;
            if (!_materialIndex.TryGetValue(def.Key, out int index))
            {
                RequireSpace(_materials.Count, def.Key);
                AddMaterial(def.Key, flags);
                changed = true;
            }
            else if (_materials[index].Flags != flags)
            {
                _materials[index] = (def.Key, flags);
                changed = true;
            }
        }

        for (int i = 1; i < game.BlockStateCount; i++)
        {
            var id = new BlockStateId((ushort)i);
            string key = game.BlockStateKey(id);
            int material = _materialIndex[game.Material(game.BlockMaterial(id)).Key];
            if (!_blockIndex.TryGetValue(key, out int index))
            {
                RequireSpace(_blocks.Count, key);
                AddBlock(key, material);
                changed = true;
            }
            else if (_blocks[index].Material != material)
            {
                _blocks[index] = (key, material);
                changed = true;
            }
        }

        var materialOf = new ushort[_materials.Count];
        var missingMaterials = new List<MaterialDef>();
        for (int i = 1; i < materialOf.Length; i++)
        {
            (string key, MaterialFlags flags) = _materials[i];
            if (game.TryGetMaterial(key, out MaterialId id))
            {
                materialOf[i] = id.Value;
            }
            else
            {
                materialOf[i] = (ushort)(game.MaterialCount + missingMaterials.Count);
                missingMaterials.Add(new MaterialDef(key, flags));
            }
        }

        var blockOf = new ushort[_blocks.Count];
        var missingBlocks = new List<(string Key, MaterialId Material)>();
        for (int i = 1; i < blockOf.Length; i++)
        {
            (string key, int material) = _blocks[i];
            if (game.TryGetBlockState(key, out BlockStateId id))
            {
                blockOf[i] = id.Value;
            }
            else
            {
                blockOf[i] = (ushort)(game.BlockStateCount + missingBlocks.Count);
                missingBlocks.Add((key, new MaterialId(materialOf[material])));
            }
        }

        registry = missingMaterials.Count + missingBlocks.Count == 0 ? game : game.WithMissing(missingMaterials, missingBlocks);
        ids = new IdTranslation(materialOf, blockOf);
        return changed;
    }

    private static void RequireSpace(int count, string key)
    {
        if (Encoding.UTF8.GetByteCount(key) > MaxKeyBytes)
        {
            throw new InvalidOperationException("The key \"" + key + "\" is longer than " + MaxKeyBytes + " bytes and cannot be stored.");
        }

        if (count > ushort.MaxValue)
        {
            throw new InvalidOperationException("The world has used " + count + " different keys, removed ones included. No more can be added.");
        }
    }

    private bool AddMaterial(string key, MaterialFlags flags)
    {
        if (!_materialIndex.TryAdd(key, _materials.Count)) return false;
        _materials.Add((key, flags));
        return true;
    }

    private bool AddBlock(string key, int material)
    {
        if (!_blockIndex.TryAdd(key, _blocks.Count)) return false;
        _blocks.Add((key, material));
        return true;
    }
}

/// <summary>Translates material and block state ids of a running world to stored numbers and back. Immutable.</summary>
public sealed class IdTranslation
{
    private readonly ushort[] _materialOf;
    private readonly ushort[] _blockOf;
    private readonly ushort[] _storedMaterial;
    private readonly ushort[] _storedBlock;

    /// <summary>Both arrays are one-to-one: index is the stored number, value the id.</summary>
    internal IdTranslation(ushort[] materialOf, ushort[] blockOf)
    {
        _materialOf = materialOf;
        _blockOf = blockOf;
        _storedMaterial = Invert(materialOf);
        _storedBlock = Invert(blockOf);
    }

    /// <summary>Stored number of a material.</summary>
    public ushort Store(MaterialId id) => _storedMaterial[id.Value];

    /// <summary>Stored number of a block state.</summary>
    public ushort Store(BlockStateId id) => _storedBlock[id.Value];

    /// <summary>Material of a stored number. False when the palette has no such entry.</summary>
    public bool TryMaterial(ushort stored, out MaterialId id)
    {
        bool known = stored < _materialOf.Length;
        id = new MaterialId(known ? _materialOf[stored] : (ushort)0);
        return known;
    }

    /// <summary>Block state of a stored number. False when the palette has no such entry.</summary>
    public bool TryBlock(ushort stored, out BlockStateId id)
    {
        bool known = stored < _blockOf.Length;
        id = new BlockStateId(known ? _blockOf[stored] : (ushort)0);
        return known;
    }

    private static ushort[] Invert(ushort[] map)
    {
        var inverse = new ushort[map.Length];
        for (int i = 0; i < map.Length; i++) inverse[map[i]] = (ushort)i;
        return inverse;
    }
}
