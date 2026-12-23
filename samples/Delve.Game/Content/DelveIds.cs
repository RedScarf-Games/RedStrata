namespace Delve.Game;

/// <summary>Item identifier. Zero is none.</summary>
public readonly record struct ItemId(ushort Value)
{
    /// <summary>No item.</summary>
    public static readonly ItemId None = default;

    /// <summary>True for the none id.</summary>
    public bool IsNone => Value == 0;
}

/// <summary>Every block type in Delve.</summary>
public enum BlockKind : byte
{
    Air, Grass, Dirt, Sand, Gravel, Sandstone, Limestone, Slate, Basalt, Bedrock, CoalOre, CopperOre, IronOre, EmberOre,
    Log, Leaves, Planks, Cobble, Workbench, Furnace, Torch, BerryBush, RedMushroom, GlowMushroom, Water, Lava, Glass, EmberHeart, Count,
}

/// <summary>Tool categories.</summary>
public enum ToolKind : byte { None, Pickaxe, Axe, Shovel, Sword }

/// <summary>Tool tiers; also the required tier to harvest a block.</summary>
public enum ToolTier : byte { Hand = 0, Wood = 1, Stone = 2, Copper = 3, Iron = 4, Ember = 5 }

/// <summary>Item categories.</summary>
public enum ItemKind : byte { Block, Tool, Food, Material, Fuel }

/// <summary>Mob types.</summary>
public enum MobKind : byte { Hare, Grazer, Crawler, Gloom, EmberImp, Count }

/// <summary>Crafting stations.</summary>
public enum CraftStation : byte { Hand, Workbench, Furnace }

/// <summary>Block render shapes.</summary>
public enum BlockShape : byte { Cube, Cutout, Cross, Fluid, None }

/// <summary>Overall game state.</summary>
public enum GamePhase : byte { Playing, Dead, Won }

/// <summary>Sound effect ids.</summary>
public enum GameSound : byte
{
    None, DigStone, DigDirt, DigWood, DigLeaves, BreakStone, BreakDirt, BreakWood, Place, StepStone, StepGrass,
    Hurt, Death, Eat, Pickup, Craft, FurnaceLit, Swing, Hit, MobGrowl, MobHurt, MobDeath, CritterChirp, Splash, LavaBubble, Click, Win, Count,
}

/// <summary>Kinds of game events.</summary>
public enum GameEventKind : byte { Sound, Toast, PlayerHurt, PlayerDied, Respawned, Won, ItemPicked, Crafted, StationOpened }
