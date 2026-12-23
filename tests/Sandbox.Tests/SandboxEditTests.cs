using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using RedStrata.World;
using Sandbox.Game;

namespace Sandbox.Tests;

/// <summary>Digging and building: who sees it, conflicts and what the server refuses.</summary>
public static class SandboxEditTests
{
    /// <summary>What one client places and digs is seen by the other.</summary>
    [Test]
    public static void EditPropagates()
    {
        using var h = new SandboxHarness();
        var a = h.AddClient("alpha", 4011);
        var b = h.AddClient("bravo", 4012);
        Assert.True(h.Join(a) && h.Join(b), "both join");
        h.Run(1000);
        var cell = new Int3(10, 9, 8);
        Assert.True(b.IsAir(cell), "bravo starts with air");

        a.Place(cell);
        h.Run(500);
        Assert.False(b.IsAir(cell), "bravo sees the block");

        a.Dig(cell);
        h.Run(500);
        Assert.True(b.IsAir(cell), "bravo sees that it is gone");
    }

    /// <summary>Two clients place into the same cell in one tick, and both see one block.</summary>
    [Test]
    public static void PlaceConflictOneWins()
    {
        using var h = new SandboxHarness();
        var a = h.AddClient("alpha", 4013);
        var b = h.AddClient("bravo", 4014);
        Assert.True(h.Join(a) && h.Join(b), "both join");
        h.Run(1000);
        var cell = new Int3(12, 9, 8);
        a.Place(cell);
        b.Place(cell);
        h.Run(500);
        Assert.False(a.IsAir(cell) || b.IsAir(cell), "both see a block");
    }

    /// <summary>Edits beyond reach and materials that do not exist are refused, and wrong messages are counted.</summary>
    [Test]
    public static void Refusals()
    {
        using var h = new SandboxHarness();
        var a = h.AddClient("alpha", 4015);
        var b = h.AddClient("bravo", 4016);
        Assert.True(h.Join(a) && h.Join(b), "both join");
        h.Run(1500);
        var far = new Int3(8, 8, 25);
        var near = new Int3(9, 10, 8);
        a.Dig(far);
        a.Place(near, new MaterialId(60000));
        a.World.Send(SandboxProtocol.Dig, [1, 2, 3]);
        h.Run(500);
        Assert.False(b.IsAir(far), "too far away");
        Assert.True(b.IsAir(near), "no such material");
        Assert.Equal(2L, h.Server.Malformed, "both are counted");
        a.Place(near);
        h.Run(500);
        Assert.False(b.IsAir(near), "the player can go on");
    }
}
