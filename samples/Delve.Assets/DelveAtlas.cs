using System;
using System.Collections.Generic;

namespace Delve.Assets;

/// <summary>Canonical ordering of the Delve texture array layers.</summary>
public static class DelveAtlas
{
    /// <summary>Width and height of every layer.</summary>
    public const int Size = 16;

    /// <summary>Layer names in atlas order, e.g. "block/dirt".</summary>
    public static readonly string[] Layers = BuildLayers();

    private static readonly Dictionary<string, int> Indices = BuildIndices();

    /// <summary>Layer index of <paramref name="name"/>, or -1 when unknown.</summary>
    public static int IndexOf(string name) => Indices.TryGetValue(name, out int i) ? i : -1;

    private static string[] BuildLayers()
    {
        var list = new List<string>();
        string[] blocks =
        {
            "air", "grass_top", "grass_side", "dirt", "sand", "gravel", "sandstone_top", "sandstone_side", "limestone", "slate", "basalt", "bedrock",
            "coal_ore", "copper_ore", "iron_ore", "ember_ore", "log_top", "log_side", "leaves", "planks", "cobble", "workbench_top", "workbench_side",
            "furnace_top", "furnace_side", "torch", "berry_bush", "red_mushroom", "glow_mushroom", "water", "lava", "glass", "ember_heart",
        };
        foreach (string b in blocks) list.Add("block/" + b);

        string[] items =
        {
            "stick", "coal", "raw_copper", "raw_iron", "copper_ingot", "iron_ingot", "ember_crystal", "berries", "mushroom", "roast_mushroom",
            "raw_meat", "cooked_meat", "torch", "drop_shadow",
        };
        foreach (string i in items) list.Add("item/" + i);
        string[] kinds = { "pickaxe", "axe", "shovel", "sword" };
        string[] tiers = { "wood", "stone", "copper", "iron", "ember" };
        foreach (string k in kinds)
            foreach (string t in tiers)
                list.Add("item/" + t + "_" + k);

        foreach (string m in new[] { "hare", "grazer", "crawler", "gloom", "ember_imp" })
            foreach (string part in new[] { "skin", "face", "accent" })
                list.Add("mob/" + m + "_" + part);

        foreach (string u in new[] { "heart_full", "heart_half", "heart_empty", "food_full", "food_half", "food_empty", "bubble", "slot", "slot_selected", "button", "button_hover", "panel", "arrow", "flame", "sun", "moon" })
            list.Add("ui/" + u);
        for (int i = 0; i < 10; i++) list.Add("fx/crack_" + i);
        return list.ToArray();
    }

    private static Dictionary<string, int> BuildIndices()
    {
        var map = new Dictionary<string, int>(Layers.Length, StringComparer.Ordinal);
        for (int i = 0; i < Layers.Length; i++)
        {
            map[Layers[i]] = i;
        }
        return map;
    }
}
