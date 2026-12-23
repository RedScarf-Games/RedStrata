#if RS_MEASURE
using System;
using System.IO;
using Delve.Game;
using RedStrata.Gameplay;
using RedStrata.Measurement;
using RedStrata.World;

namespace Delve.Android;

internal static class SelfCheckRun
{
    private const ulong Seed = 0x5EED;

    public static int Run(string dataDirectory, Action<string> print)
    {
        bool world = SelfCheck.CompareWorld("delve", Path.Combine(dataDirectory, "selfcheck"), Open, print);
        bool player = Player(Path.Combine(dataDirectory, "selfcheck-player"), print);
        print("selfcheck result: " + (world && player ? "ok" : "DIFFERENT"));
        return world && player ? 0 : 1;
    }

    private static CheckedWorld Open(string directory)
    {
        var registry = new MaterialRegistry();
        var materials = new DelveMaterials(registry, DelveContent.Create());
        var world = GameWorld.Open(new GameWorldOptions(directory, Seed, registry, new DelveGenerator()) { Layout = WorldLayout.Standard });
        return new CheckedWorld(
            world,
            [materials.Material(BlockKind.Planks), materials.Material(BlockKind.Slate)],
            [materials.BlockState(BlockKind.Glass), materials.BlockState(BlockKind.Workbench)]);
    }

    // The player record: inventory, vitals, clock and furnaces.
    private static bool Player(string directory, Action<string> print)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        byte[] written;
        var slots = new ItemStack[Inventory.Size];
        using (var game = DelveGame.Open(directory, Seed))
        {
            game.Inventory.Add(new ItemId(DelveItems.Planks), 100);
            game.Inventory.Add(new ItemId(DelveItems.Torch), 7);
            game.Inventory.Add(new ItemId(DelveItems.IronPickaxe), 1, 33);
            for (int i = 0; i < slots.Length; i++)
            {
                slots[i] = game.Inventory[i];
            }

            written = game.EncodePlayerRecord();
        }

        using (var game = DelveGame.Open(directory, Seed))
        {
            int mismatches = 0;
            for (int i = 0; i < slots.Length; i++)
            {
                if (game.Inventory[i] != slots[i])
                {
                    mismatches++;
                }
            }

            bool same = game.EncodePlayerRecord().AsSpan().SequenceEqual(written);
            print($"selfcheck player: slotMismatches={mismatches} recordBytes={written.Length} recordSame={same}");
            return mismatches == 0 && same;
        }
    }
}
#endif
