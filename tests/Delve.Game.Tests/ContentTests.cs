using System;
using System.Collections.Generic;
using RedStrata.Testing;
using RedStrata.World;

namespace Delve.Game.Tests;

/// <summary>Tests for the Delve content tables.</summary>
public sealed class ContentTests
{
    [Test]
    public void KeysAndIdsAreUnique()
    {
        DelveContent c = DelveContent.Create();
        var keys = new HashSet<string>();
        var ids = new HashSet<ushort>();
        foreach (ItemDef item in c.Items)
        {
            Assert.True(keys.Add(item.Key), item.Key);
            Assert.True(ids.Add(item.Id.Value), item.Key);
            Assert.True(c.TryItem(item.Key, out ItemId found));
            Assert.Equal(item.Id, found);
        }
        var blockKeys = new HashSet<string>();
        foreach (BlockDef b in c.Blocks)
        {
            Assert.True(blockKeys.Add(b.Key), b.Key);
        }
    }

    [Test]
    public void EveryBlockKindHasDef()
    {
        DelveContent c = DelveContent.Create();
        Assert.Equal((int)BlockKind.Count, c.Blocks.Length);
        for (int i = 0; i < (int)BlockKind.Count; i++)
        {
            Assert.Equal((BlockKind)i, c.Block((BlockKind)i).Kind);
        }
    }

    [Test]
    public void PlaceableItemsMapToBlocks()
    {
        DelveContent c = DelveContent.Create();
        foreach (ItemDef item in c.Items)
        {
            if (item.Kind == ItemKind.Block)
            {
                Assert.True(item.Places != BlockKind.Air);
                Assert.Equal(item.Id, c.BlockItem(item.Places));
            }
        }
        Assert.Equal(BlockKind.Torch, c.Item(new ItemId(DelveItems.Torch)).Places);
        Assert.True(c.BlockItem(BlockKind.Water).IsNone);
    }

    [Test]
    public void ToolTableIsComplete()
    {
        DelveContent c = DelveContent.Create();
        for (ToolKind k = ToolKind.Pickaxe; k <= ToolKind.Sword; k++)
        {
            for (ToolTier t = ToolTier.Wood; t <= ToolTier.Ember; t++)
            {
                ItemId id = c.Tool(k, t);
                Assert.False(id.IsNone);
                ItemDef d = c.Item(id);
                Assert.Equal(k, d.Tool);
                Assert.Equal(t, d.Tier);
                Assert.Equal(1, d.MaxStack);
                Assert.True(d.Durability > 0);
            }
        }
        Assert.Equal(1500, c.Item(c.Tool(ToolKind.Pickaxe, ToolTier.Ember)).Durability);
    }

    [Test]
    public void RequiredTiersChain()
    {
        DelveContent c = DelveContent.Create();
        Assert.Equal(ToolTier.Wood, c.Block(BlockKind.CoalOre).RequiredTier);
        Assert.Equal(ToolTier.Stone, c.Block(BlockKind.CopperOre).RequiredTier);
        Assert.Equal(ToolTier.Copper, c.Block(BlockKind.IronOre).RequiredTier);
        Assert.Equal(ToolTier.Iron, c.Block(BlockKind.EmberOre).RequiredTier);
        Assert.Equal(ToolTier.Ember, c.Block(BlockKind.EmberHeart).RequiredTier);
        Assert.True(c.Block(BlockKind.Bedrock).Hardness < 0);
        Assert.Equal(DelveItems.Cobble, c.Block(BlockKind.Slate).Drop.Value);
    }

    [Test]
    public void MaterialsRegisterEveryKindAndKeepOriginalKeys()
    {
        var reg = new MaterialRegistry();
        var m = new DelveMaterials(reg);
        Assert.Equal(1, m.Grass.Value);
        Assert.Equal(8, m.EmberOre.Value);
        Assert.True(reg.TryGetMaterial("delve:ember_ore", out MaterialId e));
        Assert.Equal(m.EmberOre, e);
        for (int i = 1; i < (int)BlockKind.Count; i++)
        {
            var k = (BlockKind)i;
            Assert.Equal(k, m.KindOf(m.Material(k)));
            Assert.Equal(m.Material(k), m.MaterialOf(m.BlockState(k)));
        }
        Assert.Equal(BlockKind.Air, m.KindOf(MaterialId.Air));
    }
}
