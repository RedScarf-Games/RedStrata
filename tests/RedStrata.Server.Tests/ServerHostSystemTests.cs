using System;
using System.Collections.Generic;
using RedStrata.Server;
using RedStrata.Simulation;
using RedStrata.Testing;

namespace RedStrata.Server.Tests;

/// <summary>Test module that registers one counting system through GameServerContext.AddSystem.</summary>
internal sealed class ServerHostSystemModule : IGameModule
{
    /// <summary>The system registered by this module.</summary>
    public CountingSystem System { get; } = new CountingSystem();

    /// <summary>Registers the counting system.</summary>
    public void Register(GameServerContext ctx) => ctx.AddSystem(System);
}

/// <summary>Simulation system that counts how many times the scheduler ran it.</summary>
internal sealed class CountingSystem : ISystem
{
    /// <summary>Number of Run calls observed.</summary>
    public int Runs { get; private set; }

    /// <summary>Unique system name.</summary>
    public string Name => "servergame.counting";

    /// <summary>Runs in the input phase.</summary>
    public SimPhase Phase => SimPhase.Input;

    /// <summary>Counts one run.</summary>
    public void Run(in TickContext ctx) => Runs++;
}

/// <summary>Host-level tests for GameServer wiring (module-registered systems).</summary>
public sealed class ServerHostTests
{
    /// <summary>A system added through a module runs exactly once per Step.</summary>
    [Test]
    public void ServerHostModuleSystemRunsOncePerStep()
    {
        var module = new ServerHostSystemModule();
        using var h = new ServerGameHarness(extraModules: new IGameModule[] { module });
        int before = module.System.Runs;
        h.Step(5);
        Assert.Equal(before + 5, module.System.Runs);
    }

    /// <summary>AddSystem after server start is rejected.</summary>
    [Test]
    public void ServerHostAddSystemAfterStartThrows()
    {
        using var h = new ServerGameHarness();
        Assert.Throws<InvalidOperationException>(() => h.Server.Context.AddSystem(new CountingSystem()));
    }
    /// <summary>The AfterStep hook runs once per Step, after the tick counter advances.</summary>
    [Test]
    public void ServerHostAfterStepRunsOncePerStep()
    {
        int calls = 0;
        using var h = new ServerGameHarness(afterStep: _ => calls++);
        h.Step(4);
        Assert.Equal(4, calls);
    }

    /// <summary>A server with no connected players reports an empty player list.</summary>
    [Test]
    public void ServerHostPlayersEmptyBeforeConnect()
    {
        using var h = new ServerGameHarness();
        Assert.Equal(0, h.Server.Players!.Count);
    }
}
