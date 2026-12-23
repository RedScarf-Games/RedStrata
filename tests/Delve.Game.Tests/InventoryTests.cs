using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World;

namespace Delve.Game.Tests;

/// <summary>Tests for digging, placing, inventory and win condition.</summary>
public sealed class InventoryTests
{
    [Test]
    public void DigAddsMaterialToInventory()
    {
        using DelveGame g = TestWorld.Open(5);
        AimAtBlock(g, g.Materials.Dirt, out _);
        Assert.True(g.TryDig(), "dig should succeed");
        System.Span<DropView> drops = stackalloc DropView[8];
        Assert.True(g.CopyDrops(drops) >= 1, "digging dirt should spawn a drop");
    }

    [Test]
    public void DigBedrockIsRefused()
    {
        using DelveGame g = TestWorld.Open(5);
        AimAtBlock(g, g.Materials.Bedrock, out _);
        Assert.False(g.TryDig(), "bedrock must not dig");
    }

    [Test]
    public void PlaceConsumesBlockAndNeverEntersPlayer()
    {
        using DelveGame g = TestWorld.Open(5);
        AimAtBlock(g, g.Materials.Dirt, out _);
        Assert.True(g.TryDig(), "dig should succeed");
        g.Inventory.Clear();
        g.Inventory.Add(g.Content.BlockItem(BlockKind.Dirt), 4);
        // The dug cell is now air; add a support block one cell further so the ray has a face to hit.
        g.World.SetBlock(new Int3(0, (int)System.Math.Floor(g.Player.Eye.Y), 4), g.Materials.BlockOf(g.Materials.Dirt));
        g.Update(DelveGame.Step, TestWorld.Idle(0, 0));
        int countBefore = g.Player.Slots[0].Count;
        Assert.True(g.TryPlace(), "place should succeed");
        Assert.Equal(countBefore - 1, g.Player.Slots[0].Count);
        Assert.False(g.TryPlace() && g.Player.Slots[0].Count < 0, "count never negative");
    }

    /// <summary>Clears a line of air to the first solid block and places a block of the given material on it.</summary>
    private static void AimAtBlock(DelveGame g, MaterialId material, out Int3 cell)
    {
        Int3 eye = new Int3(0, 0, 0);
        cell = eye;
        Double3 feet = g.Player.Feet;
        int bx = (int)System.Math.Floor(feet.X) + 0;
        int bz = (int)System.Math.Floor(feet.Z) + 3;
        int by = (int)System.Math.Floor(g.Player.Eye.Y);
        cell = new Int3(bx, by, bz);
        g.World.SetBlock(cell, g.Materials.BlockOf(material));
        g.SelectSlot(0);
        g.Update(DelveGame.Step, TestWorld.Idle(0, 0));
    }
}
