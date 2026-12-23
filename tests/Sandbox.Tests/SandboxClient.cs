using System;
using RedStrata.Client;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Generation;
using RedStrata.World.Voxels;
using Sandbox.Game;

namespace Sandbox.Tests;

/// <summary>A client with a predicted player that holds down <see cref="Input"/>.</summary>
public sealed class SandboxClient : IDisposable
{
    private readonly MaterialId _stone;
    private PredictedBody<Walker, WalkInput>? _body;

    /// <summary>Connects a client on the simulated network.</summary>
    public SandboxClient(SandboxHarness h, string name, ushort port)
    {
        _stone = h.StoneMaterial;
        World = RemoteWorld.Connect(Bot.Bot.Options(SandboxHarness.ServerAddress, h.Fingerprint, name) with
        {
            Materials = h.Materials,
            Field = seed => GenerationGraph.Create(new SandboxEmptyGenerator(), seed, WorldLayout.Standard, h.Materials),
            ViewRadius = 2,
            WorkerThreads = 1,
            Socket = h.Sim.CreateEndpoint(1, port),
            Clock = h.Sim,
        });
    }

    /// <summary>The world as the client sees it.</summary>
    public RemoteWorld World { get; }

    /// <summary>What the player holds down.</summary>
    public WalkInput Input { get; set; }

    /// <summary>The largest correction of the prediction so far, in metres.</summary>
    public double WorstCorrection { get; private set; }

    /// <summary>The predicted state of the own player.</summary>
    public Walker Self => _body!.State;

    /// <summary>True when the player can move.</summary>
    public bool IsReady => World.State == RemoteState.Playing;

    /// <summary>One frame.</summary>
    public void Update()
    {
        World.Update();
        if (!IsReady) return;
        _body ??= new PredictedBody<Walker, WalkInput>(World, new WalkRules(() => World.Collision, () => NoFluid.Instance));
        for (int due = World.StepsDue(); due > 0; due--) _body.Step(Input);
        WorstCorrection = Math.Max(WorstCorrection, _body.LastCorrection);
    }

    /// <summary>The state of another player as the newest snapshot has it.</summary>
    public bool TrySee(SandboxClient other, out Walker walker)
    {
        walker = default;
        if (!other.World.TryGetSelf(out Entity self)) return false;
        uint id = other.World.Entities.Get<NetId>(self).Value;
        return World.Entities.TryGetByNetId(id, out Entity copy) && World.Entities.TryGet(copy, out walker);
    }

    /// <summary>Asks for a block, of stone when no material is given.</summary>
    public void Place(Int3 cell, MaterialId? material = null) => Send(SandboxProtocol.Place, cell, material ?? _stone);

    /// <summary>Asks to dig a cell.</summary>
    public void Dig(Int3 cell) => Send(SandboxProtocol.Dig, cell, null);

    private void Send(byte intent, Int3 cell, MaterialId? material)
    {
        using var body = new ByteWriter(16);
        SandboxProtocol.WriteCell(body, cell);
        if (material is { } m) body.WriteU16(m.Value);
        Assert.True(World.Send(intent, body.WrittenSpan), "sent");
    }

    /// <summary>True when the client sees nothing in a cell.</summary>
    public bool IsAir(Int3 cell) => World.Voxels.Cell(cell).Material == MaterialId.Air;

    /// <inheritdoc />
    public void Dispose() => World.Dispose();
}
