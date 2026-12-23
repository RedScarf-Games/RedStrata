using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Server;
using RedStrata.Simulation;
using RedStrata.Testing;

namespace RedStrata.Server.Tests;

/// <summary>Module that records collision boxes under a freshly spawned player on the first system tick.</summary>
internal sealed class CollisionProbeModule : IGameModule
{
    private GameServerContext? _ctx;
    private Entity? _player;

    /// <summary>Number of solid boxes found under the player on the first tick it exists; -1 until recorded.</summary>
    public int FirstTickBoxes { get; private set; } = -1;

    /// <summary>Registers the probe system and wraps the spawn hook to capture the player entity.</summary>
    public void Register(GameServerContext ctx)
    {
        _ctx = ctx;
        Func<PlayerJoin, Entity> previous = ctx.SpawnPlayer ?? throw new InvalidOperationException("no spawn hook registered");
        ctx.SpawnPlayer = join =>
        {
            Entity e = previous(join);
            // Move the player into region (1,0), which is not resident until EnsureLoaded runs.
            ctx.Entities.Set(e, new ServerGamePos { X = 136.5, Y = 10.0, Z = 8.5 });
            _player = e;
            return e;
        };
        ctx.AddSystem(new CollisionProbeSystem(this));
    }

    /// <summary>Queries collision under the player once, then stops.</summary>
    internal void Probe(in TickContext tc)
    {
        if (FirstTickBoxes >= 0 || _player == null || _ctx == null) return;
        var boxes = new List<Aabb>();
        _ctx.Collision.CollectBoxes(new Aabb(new Double3(136.0, 0.0, 8.0), new Double3(137.0, 5.0, 9.0)), boxes);
        FirstTickBoxes = boxes.Count;
    }

    private sealed class CollisionProbeSystem : ISystem
    {
        private readonly CollisionProbeModule _owner;

        public CollisionProbeSystem(CollisionProbeModule owner) => _owner = owner;

        public string Name => "servergame.collision-probe";

        public SimPhase Phase => SimPhase.Input;

        public void Run(in TickContext ctx) => _owner.Probe(in ctx);
    }
}

/// <summary>Regression: a player's region is loaded before systems run on the tick it joins.</summary>
public sealed class ServerCollisionProbeTests
{
    /// <summary>Solid terrain under a newly joined player is visible to module systems on its first tick.</summary>
    [Test]
    public void ServerCollisionVisibleOnJoinTick()
    {
        string root = ServerGameRig.NewRoot();
        ServerGameRig.SeedSlab(root, 128, 144, 0, 5, -8, 8);
        var probe = new CollisionProbeModule();
        using var h = new ServerGameHarness(root: root, extraModules: new IGameModule[] { probe }, layoutRegions: true);
        var c = h.AddClient("alice", 5000);
        ServerGameTests.JoinUntilReady(h, c);
        Assert.True(probe.FirstTickBoxes > 0, "no collision boxes under player on join tick: " + probe.FirstTickBoxes);
    }
}
