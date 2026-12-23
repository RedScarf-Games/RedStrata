using System;
using RedStrata.World;

namespace Delve.Game;

/// <summary>Materials used by Strata Delve, registered into a <see cref="MaterialRegistry"/>.</summary>
public sealed class DelveMaterials
{
    // Registration order: the original 8 materials first (ids stay stable for existing worlds), then the rest by BlockKind.
    private static readonly BlockKind[] Order = BuildOrder();

    private readonly DelveContent _content;
    private readonly MaterialId[] _kindMaterials = new MaterialId[(int)BlockKind.Count];
    private readonly BlockStateId[] _kindBlocks = new BlockStateId[(int)BlockKind.Count];
    private readonly BlockKind[] _materialKinds;
    private readonly BlockKind[] _blockKinds;

    /// <summary>Registers (or resolves existing) Delve materials and one block state per block kind, using freshly created content.</summary>
    public DelveMaterials(MaterialRegistry registry) : this(registry, DelveContent.Create())
    {
    }

    /// <summary>Registers (or resolves existing) Delve materials and one block state per block kind.</summary>
    public DelveMaterials(MaterialRegistry registry, DelveContent content)
    {
        _content = content;
        int maxMaterial = 0;
        int maxBlock = 0;
        foreach (BlockKind kind in Order)
        {
            BlockDef def = content.Block(kind);
            if (!registry.TryGetMaterial(def.Key, out MaterialId id))
            {
                id = registry.RegisterMaterial(def.Key, def.Flags);
            }
            string blockKey = def.Key + "/block";
            if (!registry.TryGetBlockState(blockKey, out BlockStateId block))
            {
                block = registry.RegisterBlockState(blockKey, id);
            }
            _kindMaterials[(int)kind] = id;
            _kindBlocks[(int)kind] = block;
            maxMaterial = Math.Max(maxMaterial, id.Value);
            maxBlock = Math.Max(maxBlock, block.Value);
        }
        _materialKinds = new BlockKind[maxMaterial + 1];
        _blockKinds = new BlockKind[maxBlock + 1];
        foreach (BlockKind kind in Order)
        {
            _materialKinds[_kindMaterials[(int)kind].Value] = kind;
            _blockKinds[_kindBlocks[(int)kind].Value] = kind;
        }
    }

    private static BlockKind[] BuildOrder()
    {
        var first = new[]
        {
            BlockKind.Grass, BlockKind.Dirt, BlockKind.Sandstone, BlockKind.Limestone,
            BlockKind.Slate, BlockKind.Basalt, BlockKind.Bedrock, BlockKind.EmberOre,
        };
        var order = new BlockKind[(int)BlockKind.Count - 1];
        int n = 0;
        foreach (BlockKind k in first)
        {
            order[n++] = k;
        }
        for (int i = 1; i < (int)BlockKind.Count; i++)
        {
            if (Array.IndexOf(first, (BlockKind)i) < 0)
            {
                order[n++] = (BlockKind)i;
            }
        }
        return order;
    }

    // RGB colours indexed by BlockKind.
    private static readonly byte[] Colors = BuildColors();

    private static byte[] BuildColors()
    {
        var c = new byte[(int)BlockKind.Count * 3];
        void Set(BlockKind k, byte r, byte g, byte b)
        {
            c[(int)k * 3] = r;
            c[(int)k * 3 + 1] = g;
            c[(int)k * 3 + 2] = b;
        }
        Set(BlockKind.Grass, 96, 160, 64);
        Set(BlockKind.Dirt, 121, 85, 58);
        Set(BlockKind.Sand, 220, 205, 150);
        Set(BlockKind.Gravel, 130, 125, 120);
        Set(BlockKind.Sandstone, 214, 196, 140);
        Set(BlockKind.Limestone, 190, 190, 184);
        Set(BlockKind.Slate, 82, 88, 104);
        Set(BlockKind.Basalt, 58, 54, 60);
        Set(BlockKind.Bedrock, 34, 32, 36);
        Set(BlockKind.CoalOre, 50, 50, 54);
        Set(BlockKind.CopperOre, 190, 120, 80);
        Set(BlockKind.IronOre, 190, 160, 140);
        Set(BlockKind.EmberOre, 255, 140, 30);
        Set(BlockKind.Log, 100, 72, 40);
        Set(BlockKind.Leaves, 60, 130, 50);
        Set(BlockKind.Planks, 170, 130, 80);
        Set(BlockKind.Cobble, 120, 120, 120);
        Set(BlockKind.Workbench, 150, 110, 70);
        Set(BlockKind.Furnace, 100, 100, 104);
        Set(BlockKind.Torch, 255, 200, 90);
        Set(BlockKind.BerryBush, 70, 120, 60);
        Set(BlockKind.RedMushroom, 200, 50, 50);
        Set(BlockKind.GlowMushroom, 80, 220, 200);
        Set(BlockKind.Water, 50, 90, 200);
        Set(BlockKind.Lava, 255, 100, 20);
        Set(BlockKind.Glass, 200, 230, 240);
        Set(BlockKind.EmberHeart, 255, 90, 20);
        return c;
    }

    /// <summary>Material placed for a block kind (Air for <see cref="BlockKind.Air"/>).</summary>
    public MaterialId Material(BlockKind kind) => _kindMaterials[(int)kind];

    /// <summary>Block state for a block kind (None for Air).</summary>
    public BlockStateId BlockState(BlockKind kind) => _kindBlocks[(int)kind];

    /// <summary>Block kind of a material, or Air if unknown.</summary>
    public BlockKind KindOf(MaterialId id) => id.Value < _materialKinds.Length ? _materialKinds[id.Value] : BlockKind.Air;

    /// <summary>Grass surface.</summary>
    public MaterialId Grass => _kindMaterials[(int)BlockKind.Grass];
    /// <summary>Dirt layer under grass.</summary>
    public MaterialId Dirt => _kindMaterials[(int)BlockKind.Dirt];
    /// <summary>Sandstone stratum.</summary>
    public MaterialId Sandstone => _kindMaterials[(int)BlockKind.Sandstone];
    /// <summary>Limestone stratum.</summary>
    public MaterialId Limestone => _kindMaterials[(int)BlockKind.Limestone];
    /// <summary>Slate stratum.</summary>
    public MaterialId Slate => _kindMaterials[(int)BlockKind.Slate];
    /// <summary>Basalt stratum (deepest diggable rock).</summary>
    public MaterialId Basalt => _kindMaterials[(int)BlockKind.Basalt];
    /// <summary>Undiggable bottom layer.</summary>
    public MaterialId Bedrock => _kindMaterials[(int)BlockKind.Bedrock];
    /// <summary>Emissive orange crystal ore.</summary>
    public MaterialId EmberOre => _kindMaterials[(int)BlockKind.EmberOre];

    /// <summary>Returns the block state that places the given material.</summary>
    public BlockStateId BlockOf(MaterialId id)
    {
        BlockKind k = KindOf(id);
        return k == BlockKind.Air ? BlockStateId.None : _kindBlocks[(int)k];
    }

    /// <summary>Returns the material a block state places, or Air if unknown.</summary>
    public MaterialId MaterialOf(BlockStateId block)
    {
        if (block.Value >= _blockKinds.Length)
        {
            return MaterialId.Air;
        }
        BlockKind k = _blockKinds[block.Value];
        return k == BlockKind.Air ? MaterialId.Air : _kindMaterials[(int)k];
    }

    /// <summary>Display name of a Delve material, or empty when unknown.</summary>
    public string DisplayName(MaterialId id)
    {
        BlockKind k = KindOf(id);
        return k == BlockKind.Air ? string.Empty : _content.Block(k).Name;
    }

    /// <summary>Gets the render colour of a material. Returns false for unknown materials.</summary>
    public bool TryGetColor(MaterialId id, out byte r, out byte g, out byte b, out bool emissive, out bool translucent)
    {
        BlockKind k = KindOf(id);
        emissive = false;
        translucent = false;
        if (k == BlockKind.Air)
        {
            r = g = b = 0;
            return false;
        }
        int i = (int)k * 3;
        r = Colors[i];
        g = Colors[i + 1];
        b = Colors[i + 2];
        BlockDef def = _content.Block(k);
        emissive = def.LightEmission > 0 && def.Shape != BlockShape.Fluid || k == BlockKind.Lava;
        translucent = k == BlockKind.Water || k == BlockKind.Glass;
        return true;
    }
}
