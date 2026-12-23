using RedStrata.Core.Mathematics;
using RedStrata.Testing;

namespace Delve.Game.Tests;

/// <summary>Tests for dropped item entities.</summary>
public sealed class DropTests
{
    private static readonly ItemId Coal = new(DelveItems.Coal);
    private static readonly ItemId Stick = new(DelveItems.Stick);
    private static readonly ItemId Copper = new(DelveItems.RawCopper);
    private static readonly ItemId Iron = new(DelveItems.RawIron);

    private static FakeTerrain Terrain() => new();

    [Test]
    public void PickupInRangeAddsToInventoryAndEmitsEvent()
    {
        var inv = new Inventory(DelveContent.Create());
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        drops.Spawn(new ItemStack(Coal, 3, -1), new Double3(0.5, 0.3, 0), default);
        for (int i = 0; i < 4; i++)
        {
            drops.Step(Terrain(), 0.1, default, inv, ev);
        }
        Assert.Equal(0, inv.CountOf(Coal));
        Assert.Equal(1, drops.Count);
        for (int i = 0; i < 3; i++)
        {
            drops.Step(Terrain(), 0.1, default, inv, ev);
        }
        Assert.Equal(3, inv.CountOf(Coal));
        Assert.Equal(0, drops.Count);
        bool picked = false;
        bool sound = false;
        while (ev.TryPop(out GameEvent e))
        {
            if (e.Kind == GameEventKind.ItemPicked)
            {
                picked = e.A == Coal.Value && e.B == 3;
            }
            sound |= e.Sound == GameSound.Pickup;
        }
        Assert.True(picked);
        Assert.True(sound);
    }

    [Test]
    public void OutOfRangeIsNotPicked()
    {
        var inv = new Inventory(DelveContent.Create());
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        drops.Spawn(new ItemStack(Coal, 1, -1), new Double3(6, 0.3, 0), default);
        for (int i = 0; i < 20; i++)
        {
            drops.Step(Terrain(), 0.1, default, inv, ev);
        }
        Assert.Equal(0, inv.CountOf(Coal));
        Assert.Equal(1, drops.Count);
    }

    [Test]
    public void FullInventoryLeavesRemainder()
    {
        var inv = new Inventory(DelveContent.Create());
        for (int i = 0; i < Inventory.Size; i++)
        {
            inv.Set(i, new ItemStack(Stick, 1, -1));
        }
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        drops.Spawn(new ItemStack(Coal, 5, -1), new Double3(0.5, 0.3, 0), default);
        for (int i = 0; i < 10; i++)
        {
            drops.Step(Terrain(), 0.1, default, inv, ev);
        }
        Assert.Equal(1, drops.Count);
        Assert.Equal(5, drops.StackAt(0).Count);
        Assert.Equal(0, ev.Count);
    }

    [Test]
    public void NearbyDropsMerge()
    {
        var inv = new Inventory(DelveContent.Create());
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        var far = new Double3(50, 0.2, 0);
        drops.Spawn(new ItemStack(Coal, 2, -1), far, default);
        drops.Spawn(new ItemStack(Coal, 3, -1), far + new Double3(0.2, 0, 0), default);
        drops.Spawn(new ItemStack(Stick, 1, -1), far, default);
        for (int i = 0; i < 10; i++)
        {
            drops.Step(Terrain(), 0.1, default, inv, ev);
        }
        Assert.Equal(2, drops.Count);
        int coal = 0;
        for (int i = 0; i < drops.Count; i++)
        {
            if (drops.StackAt(i).Item == Coal)
            {
                coal = drops.StackAt(i).Count;
            }
        }
        Assert.Equal(5, coal);
    }

    [Test]
    public void DespawnsAfterFiveMinutes()
    {
        var inv = new Inventory(DelveContent.Create());
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        drops.Spawn(new ItemStack(Coal, 1, -1), new Double3(50, 0.2, 0), default);
        for (int i = 0; i < 299; i++)
        {
            drops.Step(Terrain(), 1.0, default, inv, ev);
        }
        Assert.Equal(1, drops.Count);
        for (int i = 0; i < 2; i++)
        {
            drops.Step(Terrain(), 1.0, default, inv, ev);
        }
        Assert.Equal(0, drops.Count);
    }

    [Test]
    public void CapacityOverflowMergesOrReplacesOldest()
    {
        var drops = new DropSystem(3);
        drops.Spawn(new ItemStack(Stick, 1, -1), new Double3(0, 1, 0), default);
        drops.Spawn(new ItemStack(Coal, 1, -1), new Double3(10, 1, 0), default);
        drops.Spawn(new ItemStack(Copper, 1, -1), new Double3(20, 1, 0), default);
        drops.Spawn(new ItemStack(Coal, 2, -1), new Double3(30, 1, 0), default);
        Assert.Equal(3, drops.Count);
        Assert.Equal(3, drops.StackAt(1).Count);
        drops.Spawn(new ItemStack(Iron, 1, -1), new Double3(40, 1, 0), default);
        Assert.Equal(3, drops.Count);
    }

    [Test]
    public void DropsFallAndRestOnFloor()
    {
        var inv = new Inventory(DelveContent.Create());
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        drops.Spawn(new ItemStack(Coal, 1, -1), new Double3(50, 5, 0), default);
        for (int i = 0; i < 40; i++)
        {
            drops.Step(Terrain(), 0.05, default, inv, ev);
        }
        var views = new DropView[4];
        Assert.Equal(1, drops.CopyViews(views));
        Assert.Near(0.0, views[0].Position.Y, 1e-3);
    }
}
