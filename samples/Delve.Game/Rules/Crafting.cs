using System;

namespace Delve.Game;

/// <summary>Crafting rules: recipe availability and atomic crafting against an inventory.</summary>
public static class Crafting
{
    /// <summary>True if the recipe's station is available. Hand recipes are available everywhere; workbench recipes need a workbench.</summary>
    public static bool StationAvailable(Recipe recipe, CraftStation available)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        return recipe.Station == CraftStation.Hand || recipe.Station == available;
    }

    /// <summary>True if the station is available and the inventory holds all inputs once. Does not check output space.</summary>
    public static bool CanCraft(Inventory inv, Recipe recipe, CraftStation available)
    {
        ArgumentNullException.ThrowIfNull(inv);
        return StationAvailable(recipe, available) && MaxCraftable(inv, recipe) > 0;
    }

    /// <summary>How many times the inputs allow the recipe to be crafted (ignores station and output space).</summary>
    public static int MaxCraftable(Inventory inv, Recipe recipe)
    {
        ArgumentNullException.ThrowIfNull(inv);
        ArgumentNullException.ThrowIfNull(recipe);
        int max = int.MaxValue;
        foreach (RecipeInput input in recipe.Inputs)
        {
            max = Math.Min(max, inv.CountOf(input.Item) / input.Count);
        }
        return max == int.MaxValue ? 0 : max;
    }

    /// <summary>
    /// Crafts up to <paramref name="times"/> times. Each craft is atomic: if the output does not fit, the inventory is restored
    /// and crafting stops. Returns the number of crafts done.
    /// </summary>
    public static int TryCraft(Inventory inv, Recipe recipe, CraftStation available, int times)
    {
        ArgumentNullException.ThrowIfNull(inv);
        ArgumentNullException.ThrowIfNull(recipe);
        if (times <= 0 || !StationAvailable(recipe, available))
        {
            return 0;
        }
        Span<ItemStack> snapshot = stackalloc ItemStack[Inventory.Size];
        int done = 0;
        while (done < times && MaxCraftable(inv, recipe) > 0)
        {
            for (int i = 0; i < Inventory.Size; i++)
            {
                snapshot[i] = inv[i];
            }
            foreach (RecipeInput input in recipe.Inputs)
            {
                inv.TryRemove(input.Item, input.Count);
            }
            if (inv.Add(recipe.Output, recipe.OutputCount) > 0)
            {
                for (int i = 0; i < Inventory.Size; i++)
                {
                    inv.Set(i, snapshot[i]);
                }
                break;
            }
            done++;
        }
        return done;
    }
}
