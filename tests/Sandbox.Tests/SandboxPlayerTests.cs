using RedStrata.Core.Mathematics;
using RedStrata.Testing;
using Sandbox.Game;

namespace Sandbox.Tests;

/// <summary>Players that see each other, walk and fall.</summary>
public static class SandboxPlayerTests
{
    /// <summary>Two clients see each other's players.</summary>
    [Test]
    public static void ClientsSeeEachOther()
    {
        using var h = new SandboxHarness();
        var a = h.AddClient("alpha", 4001);
        var b = h.AddClient("bravo", 4002);
        Assert.True(h.Join(a) && h.Join(b), "both join");
        h.Run(500);
        Assert.True(a.TrySee(b, out _) && b.TrySee(a, out _), "they see each other");
    }

    /// <summary>A player falls to the floor and walks, and the client knows it before the server answers.</summary>
    [Test]
    public static void MoveAndGravity()
    {
        using var h = new SandboxHarness();
        h.Sim.Options.LatencyMs = 50;
        h.Sim.Options.Loss = 0.05;
        var a = h.AddClient("alpha", 4003);
        var b = h.AddClient("bravo", 4004);
        Assert.True(h.Join(a) && h.Join(b), "both join");
        h.Run(1500);
        Double3 start = a.Self.Position;
        Assert.Near(start.Y, 9.0, 0.1, "on the floor");

        a.Input = new WalkInput(1, 0);
        h.Run(100);
        Assert.True(a.Self.Position.X > start.X + 0.1, "the own player moves at once");
        h.Run(1400);
        a.Input = default;
        h.Run(1000);
        Assert.True(a.Self.Position.X > start.X + 4, "it walked");
        Assert.Equal(0.0, a.WorstCorrection, "the prediction was exact");
        Assert.True(b.TrySee(a, out Walker seen), "bravo sees alpha");
        Assert.Equal(a.Self.Position, seen.Position, "at the same place");
    }

    /// <summary>The bot joins, walks and digs.</summary>
    [Test]
    public static void BotWalksAndDigs()
    {
        using var h = new SandboxHarness();
        var client = h.AddClient("bot", 4005, drive: false);
        var bot = new Bot.Bot(client.World, seed: 3);
        for (int i = 0; i < 800; i++)
        {
            h.Run(10);
            bot.Update();
        }

        Assert.True(bot.Steps is > 140 and < 165, $"one step for each tick, {bot.Steps}");
        Assert.Equal(bot.Steps / 60, bot.Digs, "it digs every 3 seconds");
        Assert.True((bot.Position - SandboxRig.Spawn).Length > 3, "it walked away");
    }
}
