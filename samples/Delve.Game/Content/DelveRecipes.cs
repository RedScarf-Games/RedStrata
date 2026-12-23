using System;
using System.Collections.Generic;

namespace Delve.Game;

/// <summary>Crafting and smelting recipe tables. Recipe ids are stable: saved data and UI may refer to them.</summary>
public static class DelveRecipes
{
    /// <summary>Furnace smelting time per item, in 60 Hz game ticks.</summary>
    public const int SmeltTicks = 200;

    private static readonly Recipe[] CraftRecipes = BuildCraft();
    private static readonly SmeltRecipe[] SmeltRecipes = BuildSmelt();

    /// <summary>All hand and workbench recipes.</summary>
    public static ReadOnlySpan<Recipe> Craft => CraftRecipes;

    /// <summary>All furnace recipes.</summary>
    public static ReadOnlySpan<SmeltRecipe> Smelt => SmeltRecipes;

    /// <summary>Finds a smelting recipe for an input item.</summary>
    public static bool TryGetSmelt(ItemId input, out SmeltRecipe recipe)
    {
        for (int i = 0; i < SmeltRecipes.Length; i++)
        {
            if (SmeltRecipes[i].Input == input)
            {
                recipe = SmeltRecipes[i];
                return true;
            }
        }
        recipe = default;
        return false;
    }

    /// <summary>Finds a craft recipe by id.</summary>
    public static bool TryGetCraft(int id, out Recipe recipe)
    {
        for (int i = 0; i < CraftRecipes.Length; i++)
        {
            if (CraftRecipes[i].Id == id)
            {
                recipe = CraftRecipes[i];
                return true;
            }
        }
        recipe = null!;
        return false;
    }

    /// <summary>Throws <see cref="InvalidOperationException"/> if any recipe references a missing item, has a bad count or a duplicate id.</summary>
    public static void Validate(DelveContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var ids = new HashSet<int>();
        foreach (Recipe r in CraftRecipes)
        {
            if (!ids.Add(r.Id))
            {
                throw new InvalidOperationException("Duplicate recipe id " + r.Id);
            }
            if (!content.HasItem(r.Output) || r.OutputCount <= 0 || r.Inputs.Length == 0)
            {
                throw new InvalidOperationException("Bad recipe " + r.Id);
            }
            foreach (RecipeInput input in r.Inputs)
            {
                if (!content.HasItem(input.Item) || input.Count <= 0)
                {
                    throw new InvalidOperationException("Bad recipe input in " + r.Id);
                }
            }
        }
        foreach (SmeltRecipe s in SmeltRecipes)
        {
            if (!content.HasItem(s.Input) || !content.HasItem(s.Output) || s.Ticks <= 0)
            {
                throw new InvalidOperationException("Bad smelt recipe for " + s.Input.Value);
            }
        }
    }

    private static ItemId I(ushort v) => new(v);

    private static Recipe R(int id, ushort output, int count, CraftStation station, params RecipeInput[] inputs) =>
        new(id, I(output), count, inputs, station);

    private static RecipeInput In(ushort item, int count) => new(I(item), count);

    private static Recipe[] BuildCraft()
    {
        var list = new List<Recipe>
        {
            R(1, DelveItems.Planks, 4, CraftStation.Hand, In(DelveItems.Log, 1)),
            R(2, DelveItems.Stick, 4, CraftStation.Hand, In(DelveItems.Planks, 2)),
            R(3, DelveItems.Workbench, 1, CraftStation.Hand, In(DelveItems.Planks, 4)),
            R(4, DelveItems.Torch, 4, CraftStation.Hand, In(DelveItems.Stick, 1), In(DelveItems.Coal, 1)),
            R(5, DelveItems.Furnace, 1, CraftStation.Workbench, In(DelveItems.Cobble, 8)),
        };
        ushort[] heads =
        [
            DelveItems.Planks, DelveItems.Cobble, DelveItems.CopperIngot, DelveItems.IronIngot, DelveItems.EmberCrystal,
        ];
        // Item ids per tool kind are consecutive over tiers: pickaxe 30, axe 35, shovel 40, sword 45.
        ushort[] firstIds = [DelveItems.WoodPickaxe, DelveItems.WoodAxe, DelveItems.WoodShovel, DelveItems.WoodSword];
        int[] headCounts = [3, 3, 1, 2];
        int[] stickCounts = [2, 2, 2, 1];
        for (int kind = 0; kind < 4; kind++)
        {
            for (int tier = 0; tier < 5; tier++)
            {
                list.Add(R(100 + kind * 10 + tier, (ushort)(firstIds[kind] + tier), 1, CraftStation.Workbench,
                    In(heads[tier], headCounts[kind]), In(DelveItems.Stick, stickCounts[kind])));
            }
        }
        return list.ToArray();
    }

    private static SmeltRecipe[] BuildSmelt() =>
    [
        new SmeltRecipe(I(DelveItems.RawCopper), I(DelveItems.CopperIngot), SmeltTicks),
        new SmeltRecipe(I(DelveItems.RawIron), I(DelveItems.IronIngot), SmeltTicks),
        new SmeltRecipe(I(DelveItems.Sand), I(DelveItems.Glass), SmeltTicks),
        new SmeltRecipe(I(DelveItems.Mushroom), I(DelveItems.RoastMushroom), SmeltTicks),
        new SmeltRecipe(I(DelveItems.RawMeat), I(DelveItems.CookedMeat), SmeltTicks),
        new SmeltRecipe(I(DelveItems.Log), I(DelveItems.Coal), SmeltTicks),
    ];
}
