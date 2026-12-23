using System;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;

namespace Delve.Game.Tests;

/// <summary>Tests for Inventory, GameEventQueue and GameClock.</summary>
public sealed class InventoryStackTests
{
    private static readonly DelveContent Content = DelveContent.Create();
    private static readonly ItemId Cobble = new(DelveItems.Cobble);
    private static readonly ItemId Dirt = new(DelveItems.Dirt);

    [Test]
    public void AddMergesThenFillsEmptyAndReturnsLeftover()
    {
        var inv = new Inventory(Content);
        Assert.Equal(0, inv.Add(Cobble, 70));
        Assert.Equal(64, inv[0].Count);
        Assert.Equal(6, inv[1].Count);
        Assert.Equal(0, inv.Add(Cobble, 10));
        Assert.Equal(16, inv[1].Count);
        Assert.Equal(80, inv.CountOf(Cobble));
        var full = new Inventory(Content);
        Assert.Equal(5, full.Add(Dirt, Inventory.Size * 64 + 5));
        Assert.Equal(Inventory.Size * 64, full.CountOf(Dirt));
    }

    [Test]
    public void TryRemoveIsAllOrNothing()
    {
        var inv = new Inventory(Content);
        inv.Add(Cobble, 10);
        Assert.False(inv.TryRemove(Cobble, 11));
        Assert.Equal(10, inv.CountOf(Cobble));
        Assert.True(inv.TryRemove(Cobble, 10));
        Assert.True(inv[0].IsEmpty);
    }

    [Test]
    public void ToolsGetDurabilityAndDoNotStack()
    {
        var inv = new Inventory(Content);
        ItemId pick = Content.Tool(ToolKind.Pickaxe, ToolTier.Wood);
        inv.Add(pick, 2);
        Assert.Equal(60, inv[0].Durability);
        Assert.Equal(1, inv[0].Count);
        Assert.Equal(1, inv[1].Count);
        Assert.False(inv.DamageTool(0, 59));
        Assert.Equal(1, inv[0].Durability);
        Assert.True(inv.DamageTool(0, 1));
        Assert.True(inv[0].IsEmpty);
    }

    [Test]
    public void ClickPickPlaceSplitMergeSwap()
    {
        var inv = new Inventory(Content);
        inv.Add(Cobble, 5);
        var cursor = default(ItemStack);
        inv.Click(0, ref cursor, true);
        Assert.Equal(3, cursor.Count);
        Assert.Equal(2, inv[0].Count);
        inv.Click(5, ref cursor, true);
        Assert.Equal(1, inv[5].Count);
        Assert.Equal(2, cursor.Count);
        inv.Click(5, ref cursor, false);
        Assert.Equal(3, inv[5].Count);
        Assert.True(cursor.IsEmpty);
        inv.Click(5, ref cursor, false);
        Assert.Equal(3, cursor.Count);
        inv.Set(7, new ItemStack(Dirt, 4, -1));
        inv.Click(7, ref cursor, false);
        Assert.Equal(Dirt, cursor.Item);
        Assert.Equal(Cobble, inv[7].Item);
        inv.Click(20, ref cursor, false);
        Assert.True(cursor.IsEmpty);
        Assert.Equal(4, inv[20].Count);
    }

    [Test]
    public void ClickMergeRespectsMaxStack()
    {
        var inv = new Inventory(Content);
        inv.Set(0, new ItemStack(Cobble, 60, -1));
        var cursor = new ItemStack(Cobble, 10, -1);
        inv.Click(0, ref cursor, false);
        Assert.Equal(64, inv[0].Count);
        Assert.Equal(6, cursor.Count);
    }

    [Test]
    public void SlotIndexIsValidated()
    {
        var inv = new Inventory(Content);
        var cursor = default(ItemStack);
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = inv[-1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => inv.Set(36, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => inv.DamageTool(36, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            var c = default(ItemStack);
            inv.Click(99, ref c, false);
        });
        Assert.True(cursor.IsEmpty);
    }

    [Test]
    public void EventQueueDropsOldestWhenFull()
    {
        var q = new GameEventQueue(3);
        for (int i = 0; i < 5; i++)
        {
            q.Push(new GameEvent(GameEventKind.Sound, GameSound.Click, Double3.Zero, i, 0, null));
        }
        Assert.Equal(3, q.Count);
        Assert.True(q.TryPop(out GameEvent e));
        Assert.Equal(2, e.A);
        Assert.True(q.TryPop(out e));
        Assert.True(q.TryPop(out e));
        Assert.Equal(4, e.A);
        Assert.False(q.TryPop(out _));
    }

    [Test]
    public void ClockDaylight()
    {
        long noon = GameClock.TicksPerDay / 4;
        Assert.Near(1.0, new GameClock(0).Daylight, 1e-9);
        Assert.Near(1.0, new GameClock(noon).Daylight, 1e-9);
        long midnight = GameClock.TicksPerDay * 3 / 4;
        Assert.True(new GameClock(midnight).Daylight < 0.2);
        GameClock neg = new(-1);
        Assert.InRange(neg.TimeOfDay, 0, 0.9999999);
        Assert.Equal(-1L, neg.Day);
        Assert.Equal(1L, new GameClock(GameClock.TicksPerDay).Day);
        Assert.InRange(new GameClock(-100000).Daylight, 0.15, 1.0);
    }
}
