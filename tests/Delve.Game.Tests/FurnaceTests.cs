using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Testing;

namespace Delve.Game.Tests;

/// <summary>Tests for FurnaceSystem.</summary>
public sealed class FurnaceTests
{
    private static readonly DelveContent Content = DelveContent.Create();
    private static readonly Int3 Cell = new(-3, 10, 7);

    private static ItemId Id(ushort v) => new(v);

    private static FurnaceSystem Loaded(ushort input, int inputCount, ushort fuel, int fuelCount)
    {
        var sys = new FurnaceSystem(Content);
        Assert.True(sys.TryOpen(Cell));
        ItemStack cursor = new(Id(input), inputCount, -1);
        sys.Click(Cell, FurnaceSystem.InputSlot, ref cursor);
        Assert.True(cursor.IsEmpty);
        if (fuelCount > 0)
        {
            cursor = new ItemStack(Id(fuel), fuelCount, -1);
            sys.Click(Cell, FurnaceSystem.FuelSlot, ref cursor);
            Assert.True(cursor.IsEmpty);
        }
        return sys;
    }

    [Test]
    public void IronSmeltsAfter200Ticks()
    {
        FurnaceSystem sys = Loaded(DelveItems.RawIron, 2, DelveItems.Coal, 1);
        var ev = new GameEventQueue();
        sys.Step(199, ev);
        Assert.True(sys.Get(Cell).Output.IsEmpty);
        sys.Step(1, ev);
        FurnaceView v = sys.Get(Cell);
        Assert.Equal(Id(DelveItems.IronIngot), v.Output.Item);
        Assert.Equal(1, v.Output.Count);
        Assert.Equal(1, v.Input.Count);
        Assert.True(v.Fuel.IsEmpty);
        Assert.True(ev.Count >= 1);
        Assert.True(ev.TryPop(out GameEvent e));
        Assert.Equal(GameSound.FurnaceLit, e.Sound);
    }

    [Test]
    public void NoFuelNoProgress()
    {
        FurnaceSystem sys = Loaded(DelveItems.RawIron, 1, 0, 0);
        sys.Step(500, new GameEventQueue());
        FurnaceView v = sys.Get(Cell);
        Assert.True(v.Output.IsEmpty);
        Assert.Equal(0.0, v.Progress01);
        Assert.Equal(0.0, v.Burn01);
    }

    [Test]
    public void FuelBurnsDown()
    {
        FurnaceSystem sys = Loaded(DelveItems.RawIron, 1, DelveItems.Coal, 1);
        sys.Step(1, new GameEventQueue());
        FurnaceView v = sys.Get(Cell);
        Assert.True(v.Burn01 > 0.9 && v.Burn01 < 1.0);
        Assert.True(v.Progress01 > 0.0);
        sys.Step(100, new GameEventQueue());
        Assert.True(sys.Get(Cell).Burn01 < v.Burn01);
    }

    [Test]
    public void FullOutputStopsProgress()
    {
        int max = Content.Item(Id(DelveItems.IronIngot)).MaxStack;
        using var w = new ByteWriter();
        w.WriteU16(1);
        w.WriteI32(Cell.X);
        w.WriteI32(Cell.Y);
        w.WriteI32(Cell.Z);
        foreach ((ushort item, int count) in new[] { (DelveItems.RawIron, 1), (DelveItems.Coal, 1), (DelveItems.IronIngot, max) })
        {
            w.WriteU16(item);
            w.WriteU8((byte)count);
            w.WriteU16(0xFFFF);
        }
        w.WriteI32(0);
        w.WriteI32(0);
        w.WriteI32(0);
        var sys = new FurnaceSystem(Content);
        var reader = new ByteReader(w.WrittenSpan);
        sys.Read(ref reader);
        sys.Step(300, new GameEventQueue());
        FurnaceView v = sys.Get(Cell);
        Assert.Equal(1, v.Input.Count);
        Assert.Equal(0.0, v.Progress01);
        Assert.Equal(1, v.Fuel.Count);
    }

    [Test]
    public void ClickTakesOutput()
    {
        FurnaceSystem sys = Loaded(DelveItems.RawIron, 1, DelveItems.Coal, 1);
        sys.Step(200, new GameEventQueue());
        ItemStack cursor = default;
        sys.Click(Cell, FurnaceSystem.OutputSlot, ref cursor);
        Assert.Equal(Id(DelveItems.IronIngot), cursor.Item);
        Assert.True(sys.Get(Cell).Output.IsEmpty);
    }

    [Test]
    public void RemoveEmitsContents()
    {
        FurnaceSystem sys = Loaded(DelveItems.RawIron, 3, DelveItems.Coal, 2);
        var dropped = new List<ItemStack>();
        sys.Remove(Cell, (in ItemStack s, Int3 c) =>
        {
            Assert.Equal(Cell, c);
            dropped.Add(s);
        });
        Assert.Equal(2, dropped.Count);
        Assert.Equal(0, sys.Count);
    }

    [Test]
    public void WriteReadRoundTrip()
    {
        FurnaceSystem sys = Loaded(DelveItems.RawIron, 3, DelveItems.Coal, 2);
        sys.Step(250, new GameEventQueue());
        using var w = new ByteWriter();
        sys.Write(w);
        var copy = new FurnaceSystem(Content);
        var r = new ByteReader(w.WrittenSpan);
        copy.Read(ref r);
        r.ExpectEnd();
        Assert.Equal(1, copy.Count);
        Assert.Equal(sys.Get(Cell), copy.Get(Cell));
    }

    [Test]
    public void TruncatedReadThrows()
    {
        FurnaceSystem sys = Loaded(DelveItems.RawIron, 3, DelveItems.Coal, 2);
        using var w = new ByteWriter();
        sys.Write(w);
        byte[] bytes = w.ToArray();
        Assert.Throws<WireFormatException>(() =>
        {
            var r = new ByteReader(bytes.AsSpan(0, bytes.Length - 3));
            new FurnaceSystem(Content).Read(ref r);
        });
    }

    [Test]
    public void OversizedCountRejected()
    {
        byte[] bytes = [0x01, 0x01];
        Assert.Throws<WireFormatException>(() =>
        {
            var r = new ByteReader(bytes);
            new FurnaceSystem(Content).Read(ref r);
        });
    }
}
