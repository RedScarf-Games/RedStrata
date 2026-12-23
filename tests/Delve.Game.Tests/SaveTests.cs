using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Gameplay;
using RedStrata.Testing;
using RedStrata.World;

namespace Delve.Game.Tests;

/// <summary>Tests for save and reload of the player and world.</summary>
public sealed class SaveTests
{
    [Test]
    public void SaveThenReopenRestoresPositionAndInventory()
    {
        string dir = TestWorld.NewDir();
        try
        {
            Double3 feet;
            int dirtCount;
            using (DelveGame g = DelveGame.Open(dir, 11))
            {
                TestWorld.Idle(g, 1.0);
                feet = g.Player.Feet;
                g.SelectSlot(0);
                dirtCount = g.Player.Slots[0].Count;
                g.Save();
            }
            using DelveGame r = DelveGame.Open(dir, 11);
            Assert.True(System.Math.Abs(r.Player.Feet.X - feet.X) < 0.01, "x restored");
            Assert.True(System.Math.Abs(r.Player.Feet.Z - feet.Z) < 0.01, "z restored");
            Assert.Equal(dirtCount, r.Player.Slots[0].Count, "inventory restored");
        }
        finally
        {
            TestWorld.Cleanup(dir);
        }
    }

    /// <summary>What is on disk while the game runs: the state after a crash.</summary>
    private static void CopyWhileOpen(string dir, string copy)
    {
        foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(file) == "world.lock") continue; // Held by the running game.
            string target = Path.Combine(copy, Path.GetRelativePath(dir, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var from = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using FileStream to = File.Create(target);
            from.CopyTo(to);
        }
    }

    [Test]
    public void TheAutosaveStoresThePlayerWithTheWorld()
    {
        string dir = TestWorld.NewDir(), crashed = TestWorld.NewDir();
        try
        {
            using DelveGame g = DelveGame.Open(dir, 11);
            Double3 at = g.Player.Feet;
            var cell = new Int3((int)Math.Floor(at.X), (int)Math.Floor(at.Y) + 5, (int)Math.Floor(at.Z));
            g.World.Voxels.SetBlock(cell, g.Materials.BlockState(BlockKind.Cobble));
            g.Inventory.Set(3, new ItemStack(new ItemId(DelveItems.Coal), 17, -1));
            TestWorld.Idle(g, 60.5); // The autosave comes after 60 s of steps.
            for (int i = 0; i < 500 && g.World.IsSaving; i++)
            {
                Thread.Sleep(10);
                g.Update(DelveGame.Step, TestWorld.Idle());
            }

            Assert.False(g.World.IsSaving, "the autosave ended");
            CopyWhileOpen(dir, crashed);
            using DelveGame r = DelveGame.Open(crashed, 11);
            Assert.True(r.World.Voxels.Solid(cell), "the block is there");
            Assert.Equal(17, r.Inventory[3].Count, "and so are the items");
            Assert.True(r.Clock.Tick >= 3600, "both from the time of the autosave");
        }
        finally
        {
            TestWorld.Cleanup(dir);
            TestWorld.Cleanup(crashed);
        }
    }

    /// <summary>A phone may end the game after it was saved in the background, without closing the world.</summary>
    [Test]
    public void AGameThatIsKilledAfterASaveComesBack()
    {
        string dir = TestWorld.NewDir(), killed = TestWorld.NewDir();
        try
        {
            using DelveGame g = DelveGame.Open(dir, 11, workerThreads: 1);
            Double3 at = g.Player.Feet;
            var cell = new Int3((int)Math.Floor(at.X), (int)Math.Floor(at.Y) + 5, (int)Math.Floor(at.Z));
            g.Save();
            g.World.Voxels.SetBlock(cell, g.Materials.BlockState(BlockKind.Cobble));
            g.Inventory.Set(3, new ItemStack(new ItemId(DelveItems.Coal), 17, -1));
            g.ClickSlot(3, false);
            Assert.True(g.Save().Ok, "saved again while it runs");
            CopyWhileOpen(dir, killed);

            using DelveGame r = DelveGame.Open(killed, 11);
            Assert.True(r.DamagedRecordCopy == null, "the player is whole");
            Assert.True(r.World.Voxels.Solid(cell), "the block is there");
            Assert.Equal(17, r.Cursor.Count, "the carried items are there");
        }
        finally
        {
            TestWorld.Cleanup(dir);
            TestWorld.Cleanup(killed);
        }
    }

    [Test]
    public void DugCellStaysDugAfterReopen()
    {
        string dir = TestWorld.NewDir();
        try
        {
            Int3 cell = new Int3(0, 0, 0);
            using (DelveGame g = DelveGame.Open(dir, 11))
            {
                cell = new Int3((int)System.Math.Floor(g.Player.Feet.X), (int)System.Math.Floor(g.Player.Feet.Y) - 1, (int)System.Math.Floor(g.Player.Feet.Z));
                g.World.SetBlock(cell, g.Materials.BlockOf(g.Materials.Dirt));
                Assert.True(g.World.Voxels.Solid(cell), "placed before dig");
                g.World.SetBlock(cell, g.Materials.BlockOf(g.Materials.Dirt));
                g.World.Voxels.Excavate(cell);
                g.Save();
            }
            using DelveGame r = DelveGame.Open(dir, 11);
            Assert.False(r.World.Voxels.Solid(cell), "dug cell should stay air");
        }
        finally
        {
            TestWorld.Cleanup(dir);
        }
    }

    [Test]
    public void V2RoundTripRestoresVitalsClockInventoryAndFurnace()
    {
        string dir = TestWorld.NewDir();
        try
        {
            Int3 furnace;
            ItemId pick;
            Double3 feet;
            using (DelveGame g = DelveGame.Open(dir, 11))
            {
                TestWorld.Idle(g, 1.0);
                pick = g.Content.Tool(ToolKind.Pickaxe, ToolTier.Wood);
                g.Inventory.Set(2, new ItemStack(pick, 1, 5));
                g.Inventory.Set(20, new ItemStack(Stage.Item(g, BlockKind.Dirt), 9, -1));
                PlayerVitals v = g.Vitals;
                v.Hunger = 13;
                g.Vitals = v;
                feet = g.Player.Feet;
                Int3 f = Stage.FeetCell(g);
                furnace = new Int3(f.X + 2, f.Y, f.Z);
                Stage.Set(g, furnace, BlockKind.Furnace);
                Assert.True(g.Furnaces.TryOpen(furnace), "furnace opened");
                var cursor = new ItemStack(new ItemId(DelveItems.RawIron), 3, -1);
                g.Furnaces.Click(furnace, FurnaceSystem.InputSlot, ref cursor);
                g.Save();
            }
            using DelveGame r = DelveGame.Open(dir, 11);
            Assert.True(r.Clock.Tick >= 60, "clock restored");
            Assert.True(r.Player.Hunger < 13.5 && r.Player.Hunger > 12, "hunger restored");
            Assert.True(Math.Abs(r.Player.Feet.X - feet.X) < 0.01, "x restored");
            Assert.Equal(5, r.Inventory[2].Durability, "tool durability");
            Assert.Equal(9, r.Inventory[20].Count, "backpack stack");
            Assert.Equal(3, r.Furnaces.Get(furnace).Input.Count, "furnace input");
        }
        finally
        {
            TestWorld.Cleanup(dir);
        }
    }

    [Test]
    public void InvalidRecordsAreRejected()
    {
        using DelveGame g = TestWorld.Open(11);
        byte[] good = g.EncodePlayerRecord();
        Assert.True(good.Length <= DelveGame.MaxPlayerRecordBytes, "within cap");
        Assert.True(g.TryLoadPlayerRecord(good), "good record loads");

        byte[] truncated = good[..(good.Length - 7)];
        Assert.False(g.TryLoadPlayerRecord(truncated), "truncated");

        byte[] badCrc = (byte[])good.Clone();
        badCrc[10] ^= 0x55;
        Assert.False(g.TryLoadPlayerRecord(badCrc), "bad crc");

        byte[] v1 = new byte[1 + 5 * 8 + 4 + 1 + 1 + 9 * 6];
        v1[0] = 1;
        Assert.False(g.TryLoadPlayerRecord(v1), "v1 record");

        Assert.False(g.TryLoadPlayerRecord(new byte[DelveGame.MaxPlayerRecordBytes + 1]), "oversized");
        Assert.False(g.TryLoadPlayerRecord(Array.Empty<byte>()), "empty");
    }

    [Test]
    public void UnknownItemIdsAreClearedOnLoad()
    {
        using DelveGame g = TestWorld.Open(11);
        g.Inventory.Set(0, new ItemStack(new ItemId(DelveItems.Coal), 4, -1));
        byte[] rec = g.EncodePlayerRecord();
        // First slot starts after: ver + 9 doubles + clock + phase + 3 spawn ints + slot count.
        int slot0 = 1 + 9 * 8 + 8 + 1 + 12 + 1;
        rec[slot0] = 0xFF;
        rec[slot0 + 1] = 0xFF;
        uint crc = RedStrata.Core.Serialization.Crc32C.Compute(rec.AsSpan(0, rec.Length - 4));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(rec.AsSpan(rec.Length - 4), crc);
        Assert.True(g.TryLoadPlayerRecord(rec), "record still valid");
        Assert.True(g.Inventory[0].IsEmpty, "unknown item cleared");
    }

    /// <summary>Opening fails with this reason and changes no file.</summary>
    private static WorldOpenException Refuses(WorldOpenError reason, string dir, ulong seed = 5)
    {
        Dictionary<string, string> before = Contents(dir);
        WorldOpenException error = Assert.Throws<WorldOpenException>(() => DelveGame.Open(dir, seed));
        Assert.Equal(reason, error.Reason);
        Dictionary<string, string> after = Contents(dir);
        Assert.Equal(before.Count, after.Count);
        foreach ((string file, string bytes) in before) Assert.Equal(bytes, after[file]);
        return error;
    }

    private static Dictionary<string, string> Contents(string dir)
    {
        var files = new Dictionary<string, string>();
        foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(file) == "world.lock") continue; // made by every attempt, and cannot be read while held
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            files.Add(file, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)));
        }

        return files;
    }

    [Test]
    public void ASaveThatCannotOpenSaysWhyAndIsNotChanged()
    {
        string dir = TestWorld.NewDir();
        try
        {
            using (DelveGame g = DelveGame.Open(dir, 5))
            {
                Assert.True(g.Save().Ok);
                Refuses(WorldOpenError.InUse, dir);
                Assert.True(g.Save().Ok, "the first game is not disturbed");
            }

            Refuses(WorldOpenError.Incompatible, dir, seed: 6);

            string manifest = Path.Combine(dir, "manifest.rsm");
            byte[] good = File.ReadAllBytes(manifest);
            File.WriteAllBytes(manifest, new byte[] { 1, 2, 3 });
            Assert.True(Refuses(WorldOpenError.Damaged, dir).InnerException is not null, "the cause is kept for the log");
            File.WriteAllBytes(manifest, good);

            string lockFile = Path.Combine(dir, "world.lock");
            File.Delete(lockFile);
            Directory.CreateDirectory(lockFile);
            Refuses(WorldOpenError.Unavailable, dir);
            Directory.Delete(lockFile);

            using DelveGame again = DelveGame.Open(dir, 5);
        }
        finally { TestWorld.Cleanup(dir); }
    }

    [Test]
    public void APlayerRecordWithDamagedBytesIsKeptAndReported()
    {
        string dir = TestWorld.NewDir();
        try
        {
            using (DelveGame g = DelveGame.Open(dir, 5)) Assert.True(g.Save().Ok);
            string record = Directory.GetFiles(Path.Combine(dir, "globals"), "player_*.rsg")[0];

            // Held by another program: the world does not open, or the next save would replace the player.
            using (new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                WorldOpenException error = Assert.Throws<WorldOpenException>(() => DelveGame.Open(dir, 5));
                Assert.Equal(WorldOpenError.Unavailable, error.Reason);
            }

            byte[] damaged = File.ReadAllBytes(record);
            damaged[^1] ^= 0x55;
            File.WriteAllBytes(record, damaged);
            string kept;
            using (DelveGame g = DelveGame.Open(dir, 5))
            {
                Assert.True(g.DamagedRecordCopy is not null, "reported");
                kept = g.DamagedRecordCopy!;
                g.SelectSlot(2);
                Assert.True(g.Save().Ok);
            }

            Assert.SequenceEqual(damaged, File.ReadAllBytes(Path.Combine(kept, Path.GetFileName(record))));
            using DelveGame again = DelveGame.Open(dir, 5);
            Assert.True(again.DamagedRecordCopy is null, "the new record is good");
            Assert.Equal(2, again.SelectedSlot);
        }
        finally { TestWorld.Cleanup(dir); }
    }

    [Test]
    public void AFailedSaveIsReportedAndLaterSucceeds()
    {
        string dir = TestWorld.NewDir();
        try
        {
            string globals = Path.Combine(dir, "globals"), aside = Path.Combine(dir, "globals.aside");
            using (DelveGame g = DelveGame.Open(dir, 5))
            {
                g.SelectSlot(4);
                Assert.True(g.Save().Ok, "first save");
                g.SelectSlot(6);
                Directory.Move(globals, aside);
                File.WriteAllText(globals, "in the way");
                Assert.False(g.Save().Ok, "the player record has no place");
                File.Delete(globals);
                Directory.Move(aside, globals);
                Assert.True(g.Save().Ok, "saved again");
            }

            using DelveGame reopened = DelveGame.Open(dir, 5);
            Assert.Equal(6, reopened.SelectedSlot);
        }
        finally { TestWorld.Cleanup(dir); }
    }

    /// <summary>The client shows a warning for as long as <see cref="DelveGame.LastSave"/> is a failure.</summary>
    [Test]
    public void AFailedAutosaveIsReportedUntilOneWorks()
    {
        string dir = TestWorld.NewDir();
        try
        {
            string globals = Path.Combine(dir, "globals"), aside = Path.Combine(dir, "globals.aside");
            using DelveGame g = DelveGame.Open(dir, 5);
            Assert.True(g.LastSave.Ok, "no save yet is no failure");
            Assert.True(g.Save().Ok, "first save");
            Directory.Move(globals, aside);
            File.WriteAllText(globals, "in the way");
            TestWorld.Idle(g, 59);
            Assert.True(g.LastSave.Ok, "before the autosave");
            IdleUntil(g, () => !g.LastSave.Ok, "the failure is reported");
            TestWorld.Idle(g, 30);
            Assert.False(g.LastSave.Ok, "and stays");
            File.Delete(globals);
            Directory.Move(aside, globals);
            IdleUntil(g, () => g.LastSave.Ok, "until the next autosave works");
        }
        finally { TestWorld.Cleanup(dir); }
    }

    private static void IdleUntil(DelveGame g, Func<bool> done, string what)
    {
        for (int i = 0; i < 70 * 60 && !done(); i++)
        {
            g.Update(DelveGame.Step, TestWorld.Idle());
            if (g.World.IsSaving) Thread.Sleep(1);
        }

        Assert.True(done(), what);
    }

    [Test]
    public void ADamagedPlayerRecordIsCopiedBeforeItIsReplaced()
    {
        string dir = TestWorld.NewDir();
        try
        {
            byte[] damaged;
            using (DelveGame g = DelveGame.Open(dir, 5))
            {
                Assert.True(g.DamagedRecordCopy is null, "a new world has no record");
                damaged = g.EncodePlayerRecord();
            }

            damaged[10] ^= 0x55;
            var registry = new MaterialRegistry();
            _ = new DelveMaterials(registry, DelveContent.Create());
            using (GameWorld world = GameWorld.Open(new GameWorldOptions(dir, 5, registry, new DelveGenerator()) { Layout = WorldLayout.Standard }))
            {
                world.Hosted.WritePlayerRecord(1, damaged);
            }

            var log = new RingLogSink(16);
            using (DelveGame g = DelveGame.Open(dir, 5, new Logger(log, "test")))
            {
                Assert.True(g.DamagedRecordCopy is not null, "reported");
                Assert.SequenceEqual(damaged, File.ReadAllBytes(g.DamagedRecordCopy!));
                Assert.True(string.Concat(log.Tail(16)).Contains("damaged", StringComparison.Ordinal), "logged");
                g.SelectSlot(2);
            }

            using (DelveGame again = DelveGame.Open(dir, 5))
            {
                Assert.True(again.DamagedRecordCopy is null, "the new record is good");
                Assert.Equal(2, again.SelectedSlot);
            }

            Assert.Equal(1, Directory.GetFiles(dir, "player-damaged-*.bin").Length);
        }
        finally { TestWorld.Cleanup(dir); }
    }
}
