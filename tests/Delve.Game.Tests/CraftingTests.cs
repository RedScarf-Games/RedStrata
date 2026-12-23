using System;
using RedStrata.Testing;

namespace Delve.Game.Tests;

/// <summary>Tests for DelveRecipes and Crafting.</summary>
public sealed class CraftingTests
{
    private static readonly DelveContent Content = DelveContent.Create();

    private static Recipe ByOutput(ushort output)
    {
        foreach (Recipe r in DelveRecipes.Craft)
        {
            if (r.Output.Value == output)
            {
                return r;
            }
        }
        throw new InvalidOperationException("No recipe for " + output);
    }

    [Test]
    public void ValidatePasses()
    {
        DelveRecipes.Validate(Content);
        Assert.True(DelveRecipes.Craft.Length >= 25);
        Assert.True(DelveRecipes.Smelt.Length >= 6);
    }

    [Test]
    public void HandRecipeConsumesAndProduces()
    {
        var inv = new Inventory(Content);
        inv.Add(new ItemId(DelveItems.Log), 2);
        Recipe planks = ByOutput(DelveItems.Planks);
        Assert.True(Crafting.CanCraft(inv, planks, CraftStation.Hand));
        Assert.Equal(1, Crafting.TryCraft(inv, planks, CraftStation.Hand, 1));
        Assert.Equal(1, inv.CountOf(new ItemId(DelveItems.Log)));
        Assert.Equal(4, inv.CountOf(new ItemId(DelveItems.Planks)));
    }

    [Test]
    public void WorkbenchRecipeRefusedAtHand()
    {
        var inv = new Inventory(Content);
        inv.Add(new ItemId(DelveItems.Cobble), 8);
        Recipe furnace = ByOutput(DelveItems.Furnace);
        Assert.False(Crafting.CanCraft(inv, furnace, CraftStation.Hand));
        Assert.Equal(0, Crafting.TryCraft(inv, furnace, CraftStation.Hand, 1));
        Assert.Equal(8, inv.CountOf(new ItemId(DelveItems.Cobble)));
        Assert.Equal(1, Crafting.TryCraft(inv, furnace, CraftStation.Workbench, 1));
    }

    [Test]
    public void TryCraftStopsWhenMaterialsRunOut()
    {
        var inv = new Inventory(Content);
        inv.Add(new ItemId(DelveItems.Log), 2);
        Recipe planks = ByOutput(DelveItems.Planks);
        Assert.Equal(2, Crafting.TryCraft(inv, planks, CraftStation.Hand, 3));
        Assert.Equal(8, inv.CountOf(new ItemId(DelveItems.Planks)));
        Assert.Equal(0, Crafting.MaxCraftable(inv, planks));
    }

    [Test]
    public void FullInventoryDoesNotLoseInputs()
    {
        var inv = new Inventory(Content);
        for (int i = 0; i < Inventory.Size - 1; i++)
        {
            inv.Set(i, new ItemStack(new ItemId(DelveItems.Dirt), 64, -1));
        }
        inv.Set(Inventory.Size - 1, new ItemStack(new ItemId(DelveItems.Log), 1, -1));
        Recipe planks = ByOutput(DelveItems.Planks);
        // Removing the only log frees one slot, 4 planks fit; use a recipe that needs two slots to overflow.
        Assert.Equal(1, Crafting.TryCraft(inv, planks, CraftStation.Hand, 5));
        var full = new Inventory(Content);
        for (int i = 0; i < Inventory.Size; i++)
        {
            full.Set(i, new ItemStack(new ItemId(DelveItems.Dirt), 64, -1));
        }
        full.Set(0, new ItemStack(new ItemId(DelveItems.Planks), 64, -1));
        Recipe sticks = ByOutput(DelveItems.Stick);
        Assert.Equal(0, Crafting.TryCraft(full, sticks, CraftStation.Hand, 1));
        Assert.Equal(64, full.CountOf(new ItemId(DelveItems.Planks)));
    }

    [Test]
    public void AllTwentyToolsCraftableAtWorkbench()
    {
        ushort[] heads =
        [
            DelveItems.Planks, DelveItems.Cobble, DelveItems.CopperIngot, DelveItems.IronIngot, DelveItems.EmberCrystal,
        ];
        ToolKind[] kinds = [ToolKind.Pickaxe, ToolKind.Axe, ToolKind.Shovel, ToolKind.Sword];
        int found = 0;
        foreach (ToolKind kind in kinds)
        {
            for (int tier = 1; tier <= 5; tier++)
            {
                ItemId tool = Content.Tool(kind, (ToolTier)tier);
                Recipe r = ByOutput(tool.Value);
                var inv = new Inventory(Content);
                inv.Add(new ItemId(heads[tier - 1]), 3);
                inv.Add(new ItemId(DelveItems.Stick), 2);
                Assert.Equal(1, Crafting.TryCraft(inv, r, CraftStation.Workbench, 1));
                Assert.Equal(1, inv.CountOf(tool));
                found++;
            }
        }
        Assert.Equal(20, found);
    }
}
