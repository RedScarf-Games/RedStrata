using System;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;

namespace Delve.Game.Tests;

/// <summary>Tests for vitals, death and respawn inside the running game.</summary>
public sealed class SurvivalIntegrationTests
{
    [Test]
    public void FallingFromHeightDamagesThePlayer()
    {
        using DelveGame g = TestWorld.Open(5);
        Stage.Settle(g);
        Double3 f = g.Player.Feet;
        g.Teleport(new Double3(f.X, f.Y + 20, f.Z));
        TestWorld.Idle(g, 4.0);
        Assert.True(g.Player.OnGround, "landed");
        Assert.True(g.Player.Health < 20, $"health {g.Player.Health}");
    }

    [Test]
    public void StandingInLavaDamages()
    {
        using DelveGame g = TestWorld.Open(5);
        Stage.Settle(g);
        Int3 f = Stage.FeetCell(g);
        for (int dy = -3; dy <= 2; dy++) Stage.Set(g, new Int3(f.X, f.Y + dy, f.Z), BlockKind.Lava);
        Stage.Set(g, new Int3(f.X, f.Y - 4, f.Z), BlockKind.Basalt);
        TestWorld.Idle(g, 1.5);
        Assert.True(g.Player.InLava, "in lava");
        Assert.True(g.Player.Health < 20, $"health {g.Player.Health}");
    }

    [Test]
    public void StarvingKillsDropsInventoryAndRespawnRestores()
    {
        using DelveGame g = TestWorld.Open(5);
        Stage.Settle(g);
        g.Inventory.Add(Stage.Item(g, BlockKind.Dirt), 7);
        PlayerVitals v = PlayerVitals.Fresh();
        v.Health = 1;
        v.Hunger = 0;
        v.Saturation = 0;
        g.Vitals = v;
        for (int i = 0; i < 60 * 20 && g.Phase != GamePhase.Dead; i++) g.Update(DelveGame.Step, TestWorld.Idle());
        Assert.True(g.Phase == GamePhase.Dead, "dead");
        Assert.Equal(0, g.Inventory.CountOf(Stage.Item(g, BlockKind.Dirt)), "inventory dropped");
        Span<DropView> drops = stackalloc DropView[16];
        Assert.True(g.CopyDrops(drops) > 0, "death drops exist");
        bool died = false;
        while (g.Events.TryPop(out GameEvent e)) died |= e.Kind == GameEventKind.PlayerDied;
        Assert.True(died, "PlayerDied event");

        g.Respawn();
        Assert.True(g.Phase == GamePhase.Playing, "playing again");
        Assert.True(g.Player.Health >= 20 - 1e-9, "full health");
        Assert.True(g.Player.Hunger >= 20 - 1e-9, "full hunger");
    }

    [Test]
    public void EatingRestoresHunger()
    {
        using DelveGame g = TestWorld.Open(5);
        Stage.Settle(g);
        ItemId cooked = new(DelveItems.CookedMeat);
        g.Inventory.Add(cooked, 2);
        PlayerVitals v = PlayerVitals.Fresh();
        v.Hunger = 5;
        g.Vitals = v;
        g.SelectSlot(0);
        g.Update(DelveGame.Step, Stage.Hold(Stage.Down, use: true));
        Assert.True(g.Player.Hunger > 5, "hunger rose");
        Assert.Equal(1, g.Inventory.CountOf(cooked), "one eaten");
    }
}
