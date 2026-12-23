using RedStrata.Core.Mathematics;
using RedStrata.Testing;

namespace Delve.Game.Tests;

/// <summary>Tests for mining rules.</summary>
public sealed class MiningTests
{
    private static ItemDef Pick(DelveContent c, ToolTier t) => c.Item(c.Tool(ToolKind.Pickaxe, t));

    [Test]
    public void ToolIsFasterThanHand()
    {
        DelveContent c = DelveContent.Create();
        BlockDef b = c.Block(BlockKind.Limestone);
        double hand = MiningRules.BreakSeconds(b, null);
        double wood = MiningRules.BreakSeconds(b, Pick(c, ToolTier.Wood));
        Assert.True(hand > wood * 2);
    }

    [Test]
    public void IronOreNeedsCopperPickaxe()
    {
        DelveContent c = DelveContent.Create();
        BlockDef iron = c.Block(BlockKind.IronOre);
        Assert.False(MiningRules.CanHarvest(iron, Pick(c, ToolTier.Stone)));
        Assert.True(MiningRules.CanHarvest(iron, Pick(c, ToolTier.Copper)));
        Assert.False(MiningRules.CanHarvest(iron, null));
    }

    [Test]
    public void BedrockIsInfinite()
    {
        DelveContent c = DelveContent.Create();
        Assert.True(double.IsPositiveInfinity(MiningRules.BreakSeconds(c.Block(BlockKind.Bedrock), Pick(c, ToolTier.Ember))));
    }

    [Test]
    public void DropCountDeterministicInRange()
    {
        DelveContent c = DelveContent.Create();
        foreach (BlockDef b in c.Blocks)
        {
            for (int i = -5; i < 5; i++)
            {
                var cell = new Int3(i, i * 3, -i);
                int n = MiningRules.RollDropCount(b, 99, cell);
                Assert.Equal(n, MiningRules.RollDropCount(b, 99, cell));
                Assert.True(n >= b.DropMin && n <= System.Math.Max(b.DropMin, b.DropMax));
            }
        }
    }
}
