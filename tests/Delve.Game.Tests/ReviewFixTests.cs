using System;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Testing;

namespace Delve.Game.Tests;

/// <summary>Regression tests for the Delve.Game review findings (save v3, drops, mobs, furnaces).</summary>
public sealed class ReviewFixTests
{
    private static byte[] Reseal(byte[] rec, int dropTail, byte version, byte[]? extra = null)
    {
        int bodyLen = rec.Length - 4 - dropTail;
        int extraLen = extra?.Length ?? 0;
        var outp = new byte[bodyLen + extraLen + 4];
        Array.Copy(rec, outp, bodyLen);
        if (extra is not null) Array.Copy(extra, 0, outp, bodyLen, extraLen);
        outp[0] = version;
        uint crc = Crc32C.Compute(outp.AsSpan(0, bodyLen + extraLen));
        BitConverter.TryWriteBytes(outp.AsSpan(bodyLen + extraLen), crc);
        return outp;
    }

    [Test]
    public void CursorAndSelectedSlotSurviveSaveAndReload()
    {
        string dir = TestWorld.NewDir();
        try
        {
            ItemStack held;
            using (DelveGame g = DelveGame.Open(dir, 11))
            {
                TestWorld.Idle(g, 0.5);
                g.SelectSlot(3);
                g.Inventory.Set(0, new ItemStack(new ItemId(DelveItems.Coal), 5, -1));
                g.ClickSlot(0, false);
                held = g.Cursor;
                Assert.True(!held.IsEmpty, "cursor holds a stack");
                g.Save();
            }
            using DelveGame r = DelveGame.Open(dir, 11);
            Assert.Equal(held.Item, r.Cursor.Item, "cursor item");
            Assert.Equal(held.Count, r.Cursor.Count, "cursor count");
            Assert.Equal(3, r.SelectedSlot, "selected slot");
        }
        finally
        {
            TestWorld.Cleanup(dir);
        }
    }

    [Test]
    public void LegacyV2RecordStillLoadsWithEmptyCursor()
    {
        string dir = TestWorld.NewDir();
        try
        {
            using DelveGame g = DelveGame.Open(dir, 11);
            TestWorld.Idle(g, 0.5);
            byte[] v3 = g.EncodePlayerRecord();
            byte[] v2 = Reseal(v3, 7, 2);
            Assert.True(g.TryLoadPlayerRecord(v2), "v2 loads");
            Assert.True(g.Cursor.IsEmpty, "cursor empty");
            Assert.True(!g.TryLoadPlayerRecord(Reseal(v3, 0, 4)), "unknown version rejected");
        }
        finally
        {
            TestWorld.Cleanup(dir);
        }
    }

    [Test]
    public void APositionFarOutsideTheWorldIsRejected()
    {
        using DelveGame g = TestWorld.Open(11);
        Double3 before = g.Player.Feet;
        foreach (double x in new[] { 1e9, 1e300, double.NaN })
        {
            byte[] record = g.EncodePlayerRecord();
            BitConverter.TryWriteBytes(record.AsSpan(1), x);
            Assert.False(g.TryLoadPlayerRecord(Reseal(record, 0, 3)), "x = " + x);
            Assert.Equal(before, g.Player.Feet);
        }
    }

    [Test]
    public void FailedLoadDoesNotCommitFurnaces()
    {
        string dir = TestWorld.NewDir();
        try
        {
            using DelveGame g = DelveGame.Open(dir, 11);
            g.Furnaces.TryOpen(new Int3(5, 5, 5));
            byte[] withFurnace = g.EncodePlayerRecord();
            g.Furnaces.Clear();
            Assert.Equal(0, g.Furnaces.Count, "cleared");
            byte[] trailing = Reseal(withFurnace, 0, 3, new byte[] { 9 });
            Assert.True(!g.TryLoadPlayerRecord(trailing), "trailing byte rejected");
            Assert.Equal(0, g.Furnaces.Count, "furnaces untouched");
            Assert.True(g.TryLoadPlayerRecord(withFurnace), "valid record loads");
            Assert.Equal(1, g.Furnaces.Count, "furnace restored");
        }
        finally
        {
            TestWorld.Cleanup(dir);
        }
    }

    [Test]
    public void FurnaceToolStacksAreClampedOnRead()
    {
        var content = DelveContent.Create();
        var sys = new FurnaceSystem(content);
        using var w = new ByteWriter(64);
        w.WriteU16(1);
        w.WriteI32(1);
        w.WriteI32(2);
        w.WriteI32(3);
        w.WriteU16(DelveItems.WoodPickaxe);
        w.WriteU8(1);
        w.WriteU16(0xFFFF);
        w.WriteU16(DelveItems.Coal);
        w.WriteU8(1);
        w.WriteU16(0x1234);
        w.WriteU16(0);
        w.WriteU8(0);
        w.WriteU16(0);
        w.WriteI32(0);
        w.WriteI32(0);
        w.WriteI32(0);
        byte[] data = w.ToArray();
        var r = new ByteReader(data);
        sys.Read(ref r);
        FurnaceView v = sys.Get(new Int3(1, 2, 3));
        int max = content.Item(new ItemId(DelveItems.WoodPickaxe)).Durability;
        Assert.Equal(max, v.Input.Durability, "tool clamped to max durability");
        Assert.Equal(-1, v.Fuel.Durability, "non-tool normalised to -1");
    }

    [Test]
    public void DropsWithDifferentDurabilityOrFullStacksDoNotMerge()
    {
        var pick = new ItemId(DelveItems.WoodPickaxe);
        var drops = new DropSystem(1);
        drops.Spawn(new ItemStack(pick, 1, 5), default, default);
        drops.Spawn(new ItemStack(pick, 1, 9), default, default);
        Assert.Equal(1, drops.Count);
        Assert.Equal(9, drops.StackAt(0).Durability, "different durability replaces instead of merging");
        Assert.Equal(1, drops.StackAt(0).Count);

        var coal = new ItemId(DelveItems.Coal);
        var d2 = new DropSystem(1);
        d2.Spawn(new ItemStack(coal, DropSystem.MaxMergedCount, -1), default, default);
        d2.Spawn(new ItemStack(coal, 1, -1), default, default);
        Assert.Equal(1, d2.StackAt(0).Count, "no merge past the max");
    }

    [Test]
    public void FullPoolEvictsWorldDropsBeforePlayerDrops()
    {
        var drops = new DropSystem(2);
        var inv = new Inventory(DelveContent.Create());
        var ev = new GameEventQueue();
        var far = new Double3(1000, 1000, 1000);
        drops.Spawn(new ItemStack(new ItemId(DelveItems.Stick), 1, -1), default, default, true);
        drops.Step(new FakeTerrain(), 1.0, far, inv, ev);
        drops.Spawn(new ItemStack(new ItemId(DelveItems.Coal), 1, -1), default, default);
        drops.Spawn(new ItemStack(new ItemId(DelveItems.Sand), 1, -1), default, default);
        drops.Spawn(new ItemStack(new ItemId(DelveItems.Gravel), 1, -1), default, default);
        Assert.Equal(2, drops.Count);
        bool hasStick = drops.StackAt(0).Item.Value == DelveItems.Stick || drops.StackAt(1).Item.Value == DelveItems.Stick;
        Assert.True(hasStick, "player drop kept although oldest");
    }

    [Test]
    public void NoSpawnWhereLightIsNotReady()
    {
        var s = new MobSystem(DelveContent.Create(), 7);
        var t = new FakeTerrain { SurfaceEnabled = true, AreaLit = false };
        var ev = new GameEventQueue();
        var drops = new DropSystem();
        for (int i = 0; i < 600; i++)
        {
            s.Step(t, i % 2, 0.05, default, true, ev, drops, out _, out _); // night and day
        }
        Assert.Equal(0, s.Count);
    }

    [Test]
    public void MobOverlapAndPushOut()
    {
        var s = new MobSystem(DelveContent.Create(), 7);
        Assert.True(s.SpawnAt(MobKind.Crawler, new Double3(0.5, 0, 0.5)), "spawned");
        Assert.True(s.OverlapsCell(new Int3(0, 0, 0)), "cell at feet overlaps");
        Assert.True(!s.OverlapsCell(new Int3(6, 0, 6)), "far cell free");

        var t = new FakeTerrain { ExtraSolid = (x, y, z) => x == 0 && y == 0 && z == 0 };
        s.Step(t, 1.0, 0.05, new Double3(0, 0, -50), true, new GameEventQueue(), new DropSystem(), out _, out _);
        Assert.True(s.PositionAt(0).Y >= 1.0 - 1e-6, "pushed above the solid cell");
    }
}
