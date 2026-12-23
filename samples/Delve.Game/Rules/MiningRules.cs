using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;

namespace Delve.Game;

/// <summary>Block breaking time and drop rules.</summary>
public static class MiningRules
{
    /// <summary>Time multiplier applied when the tool is too weak to harvest the block.</summary>
    public const double WrongTierPenalty = 3.3;

    /// <summary>Seconds to break an instantly breakable block.</summary>
    public const double InstantSeconds = 0.05;

    /// <summary>
    /// Seconds needed to break a block. time = hardness * 1.5 / speed, where speed is the tool's MiningSpeed when its kind
    /// matches the block's tool kind, else 1. Multiplied by 3.3 when the block cannot be harvested. Negative hardness is
    /// unbreakable (infinity); zero hardness takes 0.05 s.
    /// </summary>
    public static double BreakSeconds(BlockDef b, ItemDef? tool)
    {
        if (b.Hardness < 0)
        {
            return double.PositiveInfinity;
        }
        if (b.Hardness == 0)
        {
            return InstantSeconds;
        }
        double speed = 1.0;
        if (Matches(b, tool) && tool!.MiningSpeed > 0)
        {
            speed = tool.MiningSpeed;
        }
        double time = b.Hardness * 1.5 / speed;
        if (!CanHarvest(b, tool))
        {
            time *= WrongTierPenalty;
        }
        return time;
    }

    /// <summary>True when the block yields its drop with this tool.</summary>
    public static bool CanHarvest(BlockDef b, ItemDef? tool)
    {
        if (b.RequiredTier == ToolTier.Hand)
        {
            return true;
        }
        return Matches(b, tool) && tool!.Tier >= b.RequiredTier;
    }

    /// <summary>Deterministic drop count in [DropMin, DropMax] for a block broken at a cell.</summary>
    public static int RollDropCount(BlockDef b, ulong seed, Int3 cell)
    {
        int min = b.DropMin;
        int max = b.DropMax < min ? min : b.DropMax;
        if (max == min)
        {
            return min;
        }
        ulong h = Hash64.Mix3(seed, cell.X, cell.Y, cell.Z);
        return min + Hash64.Below(h, max - min + 1);
    }

    private static bool Matches(BlockDef b, ItemDef? tool)
    {
        return tool is not null && b.Tool != ToolKind.None && tool.Tool == b.Tool;
    }
}
