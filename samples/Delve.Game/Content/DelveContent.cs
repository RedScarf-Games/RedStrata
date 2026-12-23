using System;
using System.Collections.Generic;
using RedStrata.World;

namespace Delve.Game;

/// <summary>Item ids. Append-only: saved worlds store these values.</summary>
public static class DelveItems
{
    public const ushort Stick = 1, Coal = 2, RawCopper = 3, RawIron = 4, CopperIngot = 5, IronIngot = 6, EmberCrystal = 7,
        Berries = 8, Mushroom = 9, RoastMushroom = 10, RawMeat = 11, CookedMeat = 12, Torch = 13,
        Grass = 14, Dirt = 15, Sand = 16, Gravel = 17, Sandstone = 18, Limestone = 19, Slate = 20, Basalt = 21,
        Log = 22, Leaves = 23, Planks = 24, Cobble = 25, Workbench = 26, Furnace = 27, GlowMushroom = 28, Glass = 29,
        WoodPickaxe = 30, StonePickaxe = 31, CopperPickaxe = 32, IronPickaxe = 33, EmberPickaxe = 34,
        WoodAxe = 35, StoneAxe = 36, CopperAxe = 37, IronAxe = 38, EmberAxe = 39,
        WoodShovel = 40, StoneShovel = 41, CopperShovel = 42, IronShovel = 43, EmberShovel = 44,
        WoodSword = 45, StoneSword = 46, CopperSword = 47, IronSword = 48, EmberSword = 49;
}

/// <summary>All static Delve content tables (blocks and items), validated on creation.</summary>
public sealed class DelveContent
{
    private const MaterialFlags SolidFlags = MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision;
    private const MaterialFlags CutoutFlags = MaterialFlags.Solid | MaterialFlags.Collision;

    private static readonly ushort[] BlockItemIds = BuildBlockItemIds();

    private readonly BlockDef[] _blocks;
    private readonly ItemDef[] _items;
    private readonly ItemDef?[] _itemById;
    private readonly ItemId[] _blockItems;
    private readonly ItemId[] _tools = new ItemId[5 * 6];
    private readonly Dictionary<string, ItemId> _itemKeys = new(StringComparer.Ordinal);

    private DelveContent(BlockDef[] blocks, ItemDef[] items)
    {
        _blocks = blocks;
        _items = items;
        int max = 0;
        foreach (ItemDef item in items)
        {
            max = Math.Max(max, item.Id.Value);
        }
        _itemById = new ItemDef?[max + 1];
        _blockItems = new ItemId[(int)BlockKind.Count];
        foreach (ItemDef item in items)
        {
            if (item.Id.IsNone || _itemById[item.Id.Value] is not null)
            {
                throw new InvalidOperationException("Bad or duplicate item id " + item.Id.Value);
            }
            if (!_itemKeys.TryAdd(item.Key, item.Id))
            {
                throw new InvalidOperationException("Duplicate item key " + item.Key);
            }
            _itemById[item.Id.Value] = item;
            if (item.Kind == ItemKind.Block)
            {
                if (item.Places == BlockKind.Air || item.Places >= BlockKind.Count)
                {
                    throw new InvalidOperationException("Block item " + item.Key + " places nothing");
                }
                _blockItems[(int)item.Places] = item.Id;
            }
            if (item.Kind == ItemKind.Tool)
            {
                _tools[(int)item.Tool * 6 + (int)item.Tier] = item.Id;
            }
        }
    }

    /// <summary>Builds and validates the content tables; throws <see cref="InvalidOperationException"/> on bad data.</summary>
    public static DelveContent Create()
    {
        BlockDef[] blocks = BuildBlocks();
        ItemDef[] items = BuildItems();
        var content = new DelveContent(blocks, items);
        content.Validate();
        return content;
    }

    /// <summary>All block definitions indexed by <see cref="BlockKind"/>.</summary>
    public ReadOnlySpan<BlockDef> Blocks => _blocks;

    /// <summary>All item definitions in id order.</summary>
    public ReadOnlySpan<ItemDef> Items => _items;

    /// <summary>Definition of a block kind.</summary>
    public BlockDef Block(BlockKind kind) => _blocks[(int)kind];

    /// <summary>Definition of an item. Throws for unknown ids.</summary>
    public ItemDef Item(ItemId id)
    {
        if (id.Value < _itemById.Length && _itemById[id.Value] is { } def)
        {
            return def;
        }
        throw new ArgumentOutOfRangeException(nameof(id));
    }

    /// <summary>True when the item id exists.</summary>
    public bool HasItem(ItemId id) => id.Value < _itemById.Length && _itemById[id.Value] is not null;

    /// <summary>Looks an item up by key.</summary>
    public bool TryItem(string key, out ItemId id) => _itemKeys.TryGetValue(key, out id);

    /// <summary>The item that places this block, or None when it is not placeable.</summary>
    public ItemId BlockItem(BlockKind kind) => (int)kind < _blockItems.Length ? _blockItems[(int)kind] : ItemId.None;

    /// <summary>The tool item for a kind and tier (None if absent).</summary>
    public ItemId Tool(ToolKind kind, ToolTier tier) => _tools[(int)kind * 6 + (int)tier];

    private void Validate()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < _blocks.Length; i++)
        {
            BlockDef b = _blocks[i];
            if ((int)b.Kind != i)
            {
                throw new InvalidOperationException("Block table out of order at " + i);
            }
            if (!keys.Add(b.Key))
            {
                throw new InvalidOperationException("Duplicate block key " + b.Key);
            }
            if (!b.Drop.IsNone && !HasItem(b.Drop))
            {
                throw new InvalidOperationException("Block " + b.Key + " drops unknown item");
            }
            if (b.DropMin < 0 || b.DropMax < b.DropMin)
            {
                throw new InvalidOperationException("Bad drop range for " + b.Key);
            }
        }
        foreach (ItemDef item in _items)
        {
            if (item.MaxStack < 1)
            {
                throw new InvalidOperationException("Bad stack size for " + item.Key);
            }
        }
        for (int k = (int)ToolKind.Pickaxe; k <= (int)ToolKind.Sword; k++)
        {
            for (int t = (int)ToolTier.Wood; t <= (int)ToolTier.Ember; t++)
            {
                if (_tools[k * 6 + t].IsNone)
                {
                    throw new InvalidOperationException("Missing tool " + (ToolKind)k + " " + (ToolTier)t);
                }
            }
        }
    }

    private static ushort[] BuildBlockItemIds()
    {
        var ids = new ushort[(int)BlockKind.Count];
        ids[(int)BlockKind.Torch] = DelveItems.Torch;
        ids[(int)BlockKind.Grass] = DelveItems.Grass;
        ids[(int)BlockKind.Dirt] = DelveItems.Dirt;
        ids[(int)BlockKind.Sand] = DelveItems.Sand;
        ids[(int)BlockKind.Gravel] = DelveItems.Gravel;
        ids[(int)BlockKind.Sandstone] = DelveItems.Sandstone;
        ids[(int)BlockKind.Limestone] = DelveItems.Limestone;
        ids[(int)BlockKind.Slate] = DelveItems.Slate;
        ids[(int)BlockKind.Basalt] = DelveItems.Basalt;
        ids[(int)BlockKind.Log] = DelveItems.Log;
        ids[(int)BlockKind.Leaves] = DelveItems.Leaves;
        ids[(int)BlockKind.Planks] = DelveItems.Planks;
        ids[(int)BlockKind.Cobble] = DelveItems.Cobble;
        ids[(int)BlockKind.Workbench] = DelveItems.Workbench;
        ids[(int)BlockKind.Furnace] = DelveItems.Furnace;
        ids[(int)BlockKind.GlowMushroom] = DelveItems.GlowMushroom;
        ids[(int)BlockKind.Glass] = DelveItems.Glass;
        return ids;
    }

    private static BlockTextures Tex(string name) => new("block/" + name, "block/" + name, "block/" + name);

    private static BlockDef B(BlockKind kind, string key, string name, double hardness, ToolKind tool, ToolTier tier, ushort drop, int min, int max,
        BlockTextures tex, BlockShape shape, byte emit, byte opacity, MaterialFlags flags, GameSound dig, GameSound brk) =>
        new(kind, "delve:" + key, name, hardness, tool, tier, new ItemId(drop), min, max, tex, shape, emit, opacity, flags, dig, brk);

    private static BlockDef[] BuildBlocks()
    {
        const GameSound DS = GameSound.DigStone, BS = GameSound.BreakStone;
        const GameSound DD = GameSound.DigDirt, BD = GameSound.BreakDirt;
        const GameSound DW = GameSound.DigWood, BW = GameSound.BreakWood;
        const ToolKind P = ToolKind.Pickaxe, A = ToolKind.Axe, S = ToolKind.Shovel, N = ToolKind.None;
        const ToolTier H = ToolTier.Hand, Wd = ToolTier.Wood, St = ToolTier.Stone, Cu = ToolTier.Copper, Ir = ToolTier.Iron, Em = ToolTier.Ember;
        const BlockShape Cube = BlockShape.Cube;
        const ushort NoDrop = 0;
        MaterialFlags noColl = MaterialFlags.None;
        return new[]
        {
            B(BlockKind.Air, "air", "Air", -1, N, H, NoDrop, 0, 0, Tex("air"), BlockShape.None, 0, 0, MaterialFlags.None, GameSound.None, GameSound.None),
            B(BlockKind.Grass, "grass", "Grass", 0.6, S, H, DelveItems.Dirt, 1, 1, new("block/grass_top", "block/grass_side", "block/dirt"), Cube, 0, 15, SolidFlags, DD, BD),
            B(BlockKind.Dirt, "dirt", "Dirt", 0.5, S, H, DelveItems.Dirt, 1, 1, Tex("dirt"), Cube, 0, 15, SolidFlags, DD, BD),
            B(BlockKind.Sand, "sand", "Sand", 0.5, S, H, DelveItems.Sand, 1, 1, Tex("sand"), Cube, 0, 15, SolidFlags, DD, BD),
            B(BlockKind.Gravel, "gravel", "Gravel", 0.6, S, H, DelveItems.Gravel, 1, 1, Tex("gravel"), Cube, 0, 15, SolidFlags, DD, BD),
            B(BlockKind.Sandstone, "sandstone", "Sandstone", 1.5, P, Wd, DelveItems.Cobble, 1, 1, new("block/sandstone_top", "block/sandstone_side", "block/sandstone_top"), Cube, 0, 15, SolidFlags, DS, BS),
            B(BlockKind.Limestone, "limestone", "Limestone", 1.5, P, Wd, DelveItems.Cobble, 1, 1, Tex("limestone"), Cube, 0, 15, SolidFlags, DS, BS),
            B(BlockKind.Slate, "slate", "Slate", 2.0, P, Wd, DelveItems.Cobble, 1, 1, Tex("slate"), Cube, 0, 15, SolidFlags, DS, BS),
            B(BlockKind.Basalt, "basalt", "Basalt", 2.5, P, St, DelveItems.Cobble, 1, 1, Tex("basalt"), Cube, 0, 15, SolidFlags, DS, BS),
            B(BlockKind.Bedrock, "bedrock", "Bedrock", -1, N, H, NoDrop, 0, 0, Tex("bedrock"), Cube, 0, 15, SolidFlags, DS, BS),
            B(BlockKind.CoalOre, "coal_ore", "Coal ore", 3.0, P, Wd, DelveItems.Coal, 1, 2, Tex("coal_ore"), Cube, 0, 15, SolidFlags, DS, BS),
            B(BlockKind.CopperOre, "copper_ore", "Copper ore", 3.0, P, St, DelveItems.RawCopper, 1, 2, Tex("copper_ore"), Cube, 0, 15, SolidFlags, DS, BS),
            B(BlockKind.IronOre, "iron_ore", "Iron ore", 3.5, P, Cu, DelveItems.RawIron, 1, 1, Tex("iron_ore"), Cube, 0, 15, SolidFlags, DS, BS),
            B(BlockKind.EmberOre, "ember_ore", "Ember crystal ore", 4.0, P, Ir, DelveItems.EmberCrystal, 1, 2, Tex("ember_ore"), Cube, 7, 15, SolidFlags, DS, BS),
            B(BlockKind.Log, "log", "Log", 2.0, A, H, DelveItems.Log, 1, 1, new("block/log_top", "block/log_side", "block/log_top"), Cube, 0, 15, SolidFlags, DW, BW),
            B(BlockKind.Leaves, "leaves", "Leaves", 0.2, A, H, DelveItems.Stick, 0, 1, Tex("leaves"), BlockShape.Cutout, 0, 1, CutoutFlags, GameSound.DigLeaves, BD),
            B(BlockKind.Planks, "planks", "Planks", 1.5, A, H, DelveItems.Planks, 1, 1, Tex("planks"), Cube, 0, 15, SolidFlags, DW, BW),
            B(BlockKind.Cobble, "cobble", "Cobblestone", 2.0, P, Wd, DelveItems.Cobble, 1, 1, Tex("cobble"), Cube, 0, 15, SolidFlags, DS, BS),
            B(BlockKind.Workbench, "workbench", "Workbench", 1.5, A, H, DelveItems.Workbench, 1, 1, new("block/workbench_top", "block/workbench_side", "block/planks"), Cube, 0, 15, SolidFlags, DW, BW),
            B(BlockKind.Furnace, "furnace", "Furnace", 2.0, P, Wd, DelveItems.Furnace, 1, 1, new("block/furnace_top", "block/furnace_side", "block/furnace_top"), Cube, 0, 15, SolidFlags, DS, BS),
            B(BlockKind.Torch, "torch", "Torch", 0.0, N, H, DelveItems.Torch, 1, 1, Tex("torch"), BlockShape.Cross, 14, 0, noColl, DW, BW),
            B(BlockKind.BerryBush, "berry_bush", "Berry bush", 0.2, N, H, DelveItems.Berries, 1, 3, Tex("berry_bush"), BlockShape.Cross, 0, 0, noColl, GameSound.DigLeaves, BD),
            B(BlockKind.RedMushroom, "red_mushroom", "Red mushroom", 0.0, N, H, DelveItems.Mushroom, 1, 1, Tex("red_mushroom"), BlockShape.Cross, 0, 0, noColl, GameSound.DigLeaves, BD),
            B(BlockKind.GlowMushroom, "glow_mushroom", "Glow mushroom", 0.0, N, H, DelveItems.GlowMushroom, 1, 1, Tex("glow_mushroom"), BlockShape.Cross, 10, 0, noColl, GameSound.DigLeaves, BD),
            B(BlockKind.Water, "water", "Water", -1, N, H, NoDrop, 0, 0, Tex("water"), BlockShape.Fluid, 0, 2, MaterialFlags.Fluid, GameSound.None, GameSound.None),
            B(BlockKind.Lava, "lava", "Lava", -1, N, H, NoDrop, 0, 0, Tex("lava"), BlockShape.Fluid, 15, 2, MaterialFlags.Fluid, GameSound.None, GameSound.None),
            B(BlockKind.Glass, "glass", "Glass", 0.3, N, H, NoDrop, 0, 0, Tex("glass"), BlockShape.Cutout, 0, 0, CutoutFlags, DS, BS),
            B(BlockKind.EmberHeart, "ember_heart", "Ember heart", 8.0, P, Em, DelveItems.EmberCrystal, 3, 5, Tex("ember_heart"), Cube, 15, 15, SolidFlags, DS, BS),
        };
    }

    private static ItemDef Mat(ushort id, string key, string name, ItemKind kind = ItemKind.Material, int fuel = 0, int food = 0, double sat = 0) =>
        new(new ItemId(id), "delve:" + key, name, kind, 64, "item/" + key, BlockKind.Air, ToolKind.None, ToolTier.Hand, 0, 1, 1, food, sat, fuel);

    private static ItemDef Blk(ushort id, BlockKind kind, DelveContentBlockInfo info) =>
        new(new ItemId(id), info.Key, info.Name, ItemKind.Block, 64, info.Icon, kind, ToolKind.None, ToolTier.Hand, 0, 1, 1, 0, 0, info.Fuel);

    private static ItemDef[] BuildItems()
    {
        BlockDef[] blocks = BuildBlocks();
        var list = new List<ItemDef>
        {
            Mat(DelveItems.Stick, "stick", "Stick", ItemKind.Fuel, 100),
            Mat(DelveItems.Coal, "coal", "Coal", ItemKind.Fuel, 1600),
            Mat(DelveItems.RawCopper, "raw_copper", "Raw copper"),
            Mat(DelveItems.RawIron, "raw_iron", "Raw iron"),
            Mat(DelveItems.CopperIngot, "copper_ingot", "Copper ingot"),
            Mat(DelveItems.IronIngot, "iron_ingot", "Iron ingot"),
            Mat(DelveItems.EmberCrystal, "ember_crystal", "Ember crystal"),
            Mat(DelveItems.Berries, "berries", "Berries", ItemKind.Food, 0, 2, 1.0),
            Mat(DelveItems.Mushroom, "mushroom", "Mushroom", ItemKind.Food, 0, 2, 1.0),
            Mat(DelveItems.RoastMushroom, "roast_mushroom", "Roast mushroom", ItemKind.Food, 0, 5, 4.0),
            Mat(DelveItems.RawMeat, "raw_meat", "Raw meat", ItemKind.Food, 0, 3, 1.0),
            Mat(DelveItems.CookedMeat, "cooked_meat", "Cooked meat", ItemKind.Food, 0, 8, 8.0),
        };
        for (int k = 1; k < blocks.Length; k++)
        {
            ushort id = BlockItemIds[k];
            if (id == 0)
            {
                continue;
            }
            BlockDef b = blocks[k];
            string key = "delve:" + b.Key.Substring("delve:".Length);
            int fuel = b.Kind == BlockKind.Planks || b.Kind == BlockKind.Log ? 300 : 0;
            string icon = b.Kind == BlockKind.Torch ? "item/torch" : b.Textures.Top;
            list.Add(Blk(id, b.Kind, new DelveContentBlockInfo(key, b.Name, icon, fuel)));
        }
        string[] tierNames = { "wood", "stone", "copper", "iron", "ember" };
        string[] tierTitles = { "Wooden", "Stone", "Copper", "Iron", "Ember" };
        int[] durability = { 60, 130, 200, 250, 1500 };
        double[] speed = { 2, 4, 5, 6, 9 };
        int[] sword = { 4, 5, 6, 7, 9 };
        string[] kindNames = { "pickaxe", "axe", "shovel", "sword" };
        int[] attackOffset = { 2, 1, 3, 0 };
        for (int kind = 0; kind < 4; kind++)
        {
            for (int t = 0; t < 5; t++)
            {
                ushort id = (ushort)(DelveItems.WoodPickaxe + kind * 5 + t);
                string key = tierNames[t] + "_" + kindNames[kind];
                string title = tierTitles[t] + " " + kindNames[kind];
                list.Add(new ItemDef(new ItemId(id), "delve:" + key, title, ItemKind.Tool, 1, "item/" + key, BlockKind.Air,
                    (ToolKind)(kind + 1), (ToolTier)(t + 1), durability[t], kind == 3 ? 1.5 : speed[t], sword[t] - attackOffset[kind], 0, 0, 0));
            }
        }
        list.Sort(static (a, b) => a.Id.Value.CompareTo(b.Id.Value));
        return list.ToArray();
    }

    private readonly record struct DelveContentBlockInfo(string Key, string Name, string Icon, int Fuel);
}
