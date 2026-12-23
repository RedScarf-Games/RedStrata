using RedStrata.World;

namespace Delve.Game;

/// <summary>Texture names for the three face groups of a block.</summary>
public readonly record struct BlockTextures(string Top, string Side, string Bottom);

/// <summary>Static block definition. Hardness below zero means unbreakable.</summary>
public sealed record BlockDef(BlockKind Kind, string Key, string Name, double Hardness, ToolKind Tool, ToolTier RequiredTier,
    ItemId Drop, int DropMin, int DropMax, BlockTextures Textures, BlockShape Shape, byte LightEmission, byte LightOpacity,
    MaterialFlags Flags, GameSound DigSound, GameSound BreakSound);

/// <summary>Static item definition.</summary>
public sealed record ItemDef(ItemId Id, string Key, string Name, ItemKind Kind, int MaxStack, string Icon, BlockKind Places,
    ToolKind Tool, ToolTier Tier, int Durability, double MiningSpeed, int AttackDamage, int Food, double Saturation, int FuelTicks);

/// <summary>One recipe ingredient.</summary>
public readonly record struct RecipeInput(ItemId Item, int Count);

/// <summary>Crafting recipe.</summary>
public sealed record Recipe(int Id, ItemId Output, int OutputCount, RecipeInput[] Inputs, CraftStation Station);

/// <summary>Furnace smelting recipe.</summary>
public readonly record struct SmeltRecipe(ItemId Input, ItemId Output, int Ticks);

/// <summary>Static mob definition.</summary>
public sealed record MobDef(MobKind Kind, string Name, bool Hostile, int MaxHealth, int AttackDamage, double Speed, double HalfWidth, double Height,
    double SightRange, int MinDepthY, int MaxDepthY, ItemId Drop, int DropMin, int DropMax, GameSound Ambient);
