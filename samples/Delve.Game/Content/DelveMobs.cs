using System;
using RedStrata.Physics.Character;

namespace Delve.Game;

/// <summary>Static mob definition table. MinDepthY and MaxDepthY bound the world Y a hostile mob may spawn at.</summary>
public static class DelveMobs
{
    private const int NoLimitLow = -100000;
    private const int NoLimitHigh = 100000;

    private static readonly MobDef[] Table =
    [
        new MobDef(MobKind.Hare, "Hare", false, 4, 0, 3.2, 0.25, 0.5, 0, NoLimitLow, NoLimitHigh,
            new ItemId(DelveItems.RawMeat), 0, 1, GameSound.CritterChirp),
        new MobDef(MobKind.Grazer, "Grazer", false, 10, 0, 1.6, 0.4, 1.2, 0, NoLimitLow, NoLimitHigh,
            new ItemId(DelveItems.RawMeat), 1, 2, GameSound.CritterChirp),
        new MobDef(MobKind.Crawler, "Crawler", true, 14, 3, 2.6, 0.35, 0.9, 14, NoLimitLow, 40,
            new ItemId(DelveItems.Stick), 0, 1, GameSound.MobGrowl),
        new MobDef(MobKind.Gloom, "Gloom", true, 20, 5, 3.4, 0.35, 1.7, 18, NoLimitLow, 0,
            new ItemId(DelveItems.Coal), 0, 2, GameSound.MobGrowl),
        new MobDef(MobKind.EmberImp, "Ember imp", true, 24, 7, 3.0, 0.3, 1.2, 20, NoLimitLow, -30,
            new ItemId(DelveItems.EmberCrystal), 0, 1, GameSound.MobGrowl),
    ];

    /// <summary>How a kind of mob moves. Heavier than the player, and it walks up whole blocks.</summary>
    public static BodySettings BodyOf(MobDef def) =>
        new(def.HalfWidth, def.Height) { Gravity = 28, StepHeight = 1, FluidDrag = 3, FloatSpeed = 2.0 / 3.0 };

    /// <summary>Definition for a mob kind.</summary>
    public static MobDef Get(MobKind kind)
    {
        int i = (int)kind;
        if ((uint)i >= (uint)Table.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }
        return Table[i];
    }
}
