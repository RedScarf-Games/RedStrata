using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace Delve.Game.Tests;

/// <summary>
/// A world that the first published version of Delve wrote, in save format 1. It has every block, pools, caves, furnaces and a full inventory, in
/// seven regions on both sides of zero. The text file beside it lists the player, the furnaces and every cell that differs from the generated terrain,
/// as that version read them. Neither may ever change: players have such worlds.
/// </summary>
public sealed class OldWorldTests
{
    private const ulong Seed = 20261219;

    private static string Fixtures => Path.Combine(AppContext.BaseDirectory, "Fixtures");

    private static string CopyOfTheWorld()
    {
        string from = Path.Combine(Fixtures, "format1"), dir = TestWorld.NewDir();
        foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(dir, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        return dir;
    }

    /// <summary>The player and the furnaces, in the words of the text file.</summary>
    private static IEnumerable<string> PlayerLines(DelveGame g)
    {
        string Text(ItemStack s) => s.IsEmpty ? "-" : $"{g.Content.Item(s.Item).Name.Replace(' ', '_')} {s.Count} {s.Durability}";
        CultureInfo inv = CultureInfo.InvariantCulture;
        PlayerView p = g.Player;
        PlayerVitals v = g.Vitals;
        yield return string.Create(inv, $"feet {p.Feet.X:F4} {p.Feet.Y:F4} {p.Feet.Z:F4} yaw {p.Yaw:F4} {p.Pitch:F4}");
        yield return string.Create(inv, $"vitals {v.Health} {v.Hunger} {v.Saturation} {v.Air}");
        yield return $"clock {g.Clock.Tick} {g.Phase} {g.HasWon}";
        yield return $"selected {g.SelectedSlot} cursor {Text(g.Cursor)}";
        for (int i = 0; i < Inventory.Size; i++) yield return $"slot {i} {Text(g.Inventory[i])}";
        yield return $"furnaces {g.Furnaces.Count}";
        foreach (int x in new[] { 6, 8, 10 })
        {
            Assert.True(g.Furnaces.Get(new Int3(x, 90, 3), out FurnaceView f), "furnace at " + x);
            yield return string.Create(inv, $"furnace {x} {Text(f.Input)} | {Text(f.Fuel)} | {Text(f.Output)} | {f.Burn01:F5} {f.Progress01:F5}");
        }
    }

    private static void AssertCells(DelveGame g, string[] expected, string when)
    {
        int cells = 0;
        ChunkPos loaded = default;
        foreach (string[] w in expected.Where(static line => line.StartsWith("cell ", StringComparison.Ordinal)).Select(static line => line.Split(' ')))
        {
            var cell = new Int3(int.Parse(w[1], CultureInfo.InvariantCulture), int.Parse(w[2], CultureInfo.InvariantCulture), int.Parse(w[3], CultureInfo.InvariantCulture));
            ChunkPos chunk = WorldLayout.ChunkOf(cell);
            if (cells++ == 0 || chunk != loaded)
            {
                g.Teleport(new Double3(cell.X + 0.5, 110, cell.Z + 0.5)); // loads the area
                loaded = chunk;
            }

            CellInfo found = g.World.Voxels.Cell(cell);
            string text = $"{g.Materials.KindOf(found.Material)} {g.Materials.KindOf(found.Fluid)} {(found.Block.Value != 0 ? "block" : "ground")}";
            Assert.Equal($"{w[4]} {w[5]} {w[6]}", text, $"{cell} {when}");
        }

        Assert.Equal(714, cells, "cells in the list");
    }

    [Test]
    public void AWorldOfTheFirstVersionLosesNothing()
    {
        string[] expected = File.ReadAllLines(Path.Combine(Fixtures, "format1.txt"));
        string dir = CopyOfTheWorld();
        try
        {
            string[] player;
            Double3 feet;
            using (DelveGame g = DelveGame.Open(dir, Seed))
            {
                Assert.True(g.DamagedRecordCopy is null, "the player is whole");
                player = PlayerLines(g).ToArray();
                Assert.SequenceEqual(expected.Take(player.Length).ToArray(), player);
                feet = g.Player.Feet;
                Assert.True(g.Save().Ok, "saved in the new format before the far places were visited");
            }

            using (DelveGame g = DelveGame.Open(dir, Seed))
            {
                Assert.SequenceEqual(player, PlayerLines(g).ToArray());
                AssertCells(g, expected, "after the first save");
                g.World.Voxels.Excavate(new Int3(-300, 5, -299));
                g.Teleport(feet);
                Assert.True(g.Save().Ok, "saved after a change far away");
            }

            using DelveGame last = DelveGame.Open(dir, Seed);
            AssertCells(last, expected, "after the second save");
        }
        finally { TestWorld.Cleanup(dir); }
    }
}
