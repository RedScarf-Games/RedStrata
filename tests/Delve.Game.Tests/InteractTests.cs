using System;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;

namespace Delve.Game.Tests;

/// <summary>Helpers that set up a small controlled stage next to the spawn point.</summary>
internal static class Stage
{
    /// <summary>Look pitch pointing nearly straight down.</summary>
    public const double Down = -1.5;

    public static ItemId Item(DelveGame g, BlockKind kind) => g.Content.BlockItem(kind);

    public static void Set(DelveGame g, Int3 cell, BlockKind kind) =>
        g.World.SetBlock(cell, kind == BlockKind.Air ? default : g.Materials.BlockState(kind));

    public static Int3 FeetCell(DelveGame g)
    {
        Double3 f = g.Player.Feet;
        return new Int3((int)Math.Floor(f.X), (int)Math.Floor(f.Y), (int)Math.Floor(f.Z));
    }

    /// <summary>Clears the cells in front of the player (+Z) and puts <paramref name="kind"/> two cells ahead at eye height.</summary>
    public static Int3 Wall(DelveGame g, BlockKind kind)
    {
        Int3 f = FeetCell(g);
        for (int dy = 0; dy < 3; dy++)
        {
            Set(g, new Int3(f.X, f.Y + dy, f.Z + 1), BlockKind.Air);
            Set(g, new Int3(f.X, f.Y + dy, f.Z + 2), BlockKind.Air);
        }
        var wall = new Int3(f.X, f.Y + 1, f.Z + 2);
        Set(g, wall, kind);
        return wall;
    }

    public static PlayerInput Hold(double pitch, bool attack = false, bool use = false) =>
        new(0, pitch, false, false, false, false, false, false, attack, use);

    public static void Settle(DelveGame g) => TestWorld.Idle(g, 1.0);
}

/// <summary>Tests for digging, placing, crafting and stations.</summary>
public sealed class InteractTests
{
    [Test]
    public void DiggingDirtByHandTakesBreakSecondsAndYieldsPickedUpDrop()
    {
        using DelveGame g = TestWorld.Open(5);
        Stage.Settle(g);
        Int3 cell = Stage.FeetCell(g);
        cell = new Int3(cell.X, cell.Y - 1, cell.Z);
        Stage.Set(g, cell, BlockKind.Dirt);
        double expected = MiningRules.BreakSeconds(g.Content.Block(BlockKind.Dirt), null);
        int ticks = 0;
        PlayerInput dig = Stage.Hold(Stage.Down, attack: true);
        while (g.World.Voxels.Solid(cell) && ticks < 60 * 30)
        {
            g.Update(DelveGame.Step, dig);
            ticks++;
        }
        Assert.False(g.World.Voxels.Solid(cell), "dirt should be broken");
        double seconds = ticks / 60.0;
        Assert.True(Math.Abs(seconds - expected) < 0.2, $"took {seconds}s expected about {expected}s");
        TestWorld.Idle(g, 2.0);
        Assert.True(g.Inventory.CountOf(Stage.Item(g, BlockKind.Dirt)) >= 1, "dirt drop should be picked up");
    }

    [Test]
    public void StoneByHandYieldsNoDrop()
    {
        using DelveGame g = TestWorld.Open(5);
        Stage.Settle(g);
        Int3 wall = Stage.Wall(g, BlockKind.Slate);
        Assert.True(g.Content.Block(BlockKind.Slate).RequiredTier != ToolTier.Hand, "slate needs a tool");
        PlayerInput dig = Stage.Hold(0, attack: true);
        int ticks = 0;
        while (g.World.Voxels.Solid(wall) && ticks < 60 * 60)
        {
            g.Update(DelveGame.Step, dig);
            ticks++;
        }
        Assert.False(g.World.Voxels.Solid(wall), "slate should break eventually");
        TestWorld.Idle(g, 1.5);
        Span<DropView> drops = stackalloc DropView[8];
        Assert.Equal(0, g.CopyDrops(drops), "no drop expected");
        Assert.Equal(0, g.Inventory.CountOf(Stage.Item(g, BlockKind.Slate)), "nothing picked up");
    }

    [Test]
    public void PlacingABlockConsumesIt()
    {
        using DelveGame g = TestWorld.Open(5);
        Stage.Settle(g);
        Int3 wall = Stage.Wall(g, BlockKind.Cobble);
        ItemId dirt = Stage.Item(g, BlockKind.Dirt);
        g.Inventory.Add(dirt, 5);
        g.SelectSlot(0);
        g.Update(DelveGame.Step, Stage.Hold(0, use: true));
        g.Update(DelveGame.Step, Stage.Hold(0));
        var placed = new Int3(wall.X, wall.Y, wall.Z - 1);
        Assert.True(g.World.Voxels.Solid(placed), "block should be placed against the wall");
        Assert.Equal(4, g.Inventory.CountOf(dirt), "one dirt consumed");
    }

    [Test]
    public void CraftingPlanksFromLogs()
    {
        using DelveGame g = TestWorld.Open(5);
        ItemId log = Stage.Item(g, BlockKind.Log);
        ItemId planks = Stage.Item(g, BlockKind.Planks);
        g.Inventory.Add(log, 2);
        Recipe? recipe = null;
        foreach (Recipe r in DelveRecipes.Craft)
        {
            if (r.Output == planks && r.Station == CraftStation.Hand) { recipe = r; break; }
        }
        Assert.True(recipe is not null, "planks recipe exists");
        Assert.Equal(1, g.Craft(recipe!, 1), "one craft");
        Assert.Equal(recipe!.OutputCount, g.Inventory.CountOf(planks), "planks produced");
        Assert.Equal(1, g.Inventory.CountOf(log), "one log left");
    }

    [Test]
    public void UsingAWorkbenchOpensItAndCursorReturnsOnClose()
    {
        using DelveGame g = TestWorld.Open(5);
        Stage.Settle(g);
        Int3 wall = Stage.Wall(g, BlockKind.Workbench);
        g.Update(DelveGame.Step, Stage.Hold(0, use: true));
        Assert.True(g.OpenStation == CraftStation.Workbench, "workbench open");
        Assert.True(g.OpenStationCell == wall, "station cell remembered");
        g.Inventory.Add(Stage.Item(g, BlockKind.Dirt), 3);
        g.ClickSlot(0, false);
        Assert.Equal(3, g.Cursor.Count, "cursor picked the stack");
        g.CloseStation();
        Assert.True(g.OpenStation is null, "closed");
        Assert.Equal(3, g.Inventory.CountOf(Stage.Item(g, BlockKind.Dirt)), "cursor returned");
    }

    [Test]
    public void BreakingEmberHeartWithEmberPickaxeWins()
    {
        using DelveGame g = TestWorld.Open(5);
        Stage.Settle(g);
        Int3 heart = Stage.Wall(g, BlockKind.EmberHeart);
        g.Inventory.Add(g.Content.Tool(ToolKind.Pickaxe, ToolTier.Ember), 1);
        g.SelectSlot(0);
        PlayerInput dig = Stage.Hold(0, attack: true);
        for (int i = 0; i < 60 * 30 && g.Phase != GamePhase.Won; i++) g.Update(DelveGame.Step, dig);
        Assert.True(g.Phase == GamePhase.Won, "phase Won");
        Assert.True(g.HasWon, "HasWon");
        Assert.False(g.World.Voxels.Solid(heart), "heart removed");
        bool sawWon = false;
        while (g.Events.TryPop(out GameEvent e)) sawWon |= e.Kind == GameEventKind.Won;
        Assert.True(sawWon, "Won event");
        g.ContinueAfterWin();
        Assert.True(g.Phase == GamePhase.Playing, "play continues");
    }
}
