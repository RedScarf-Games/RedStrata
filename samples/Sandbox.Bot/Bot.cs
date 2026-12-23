using System;
using RedStrata.Client;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities.Serialization;
using RedStrata.Hosting;
using RedStrata.Net;
using RedStrata.Net.Security;
using RedStrata.Server.BuiltIn;
using RedStrata.World;
using RedStrata.World.Fluids;
using RedStrata.World.Generation;
using RedStrata.World.Generation.Reference;
using Sandbox.Game;

namespace Sandbox.Bot;

/// <summary>A player without a person: it walks, turns every 4 seconds, and digs the ground ahead every 3 seconds.</summary>
public sealed class Bot(RemoteWorld world, ulong seed)
{
    private const int TurnSeconds = 4, DigSeconds = 3;
    private PredictedBody<Walker, WalkInput>? _body;
    private WalkInput _input;
    private ulong _random = seed;

    /// <summary>Steps made and digs asked for.</summary>
    public int Steps { get; private set; }

    /// <inheritdoc cref="Steps"/>
    public int Digs { get; private set; }

    /// <summary>Where the bot is; zero before it is in the world.</summary>
    public Double3 Position => _body?.State.Position ?? default;

    /// <summary>What a client needs for a server with the built-in world.</summary>
    public static RemoteWorldOptions Options(NetAddress server, byte[] fingerprint, string name)
    {
        MaterialRegistry materials = SandboxDefaults.CreateMaterials();
        materials.Freeze();
        var codecs = new ComponentCodecRegistry();
        Walker.Register(codecs);
        codecs.Freeze();
        return new RemoteWorldOptions(server, name, new PinnedTrustStore(BclCryptoProvider.Instance, server, fingerprint), WorldLayout.Standard,
            materials, seed => GenerationGraph.Create(new HillsGenerator(), seed, WorldLayout.Standard, materials), codecs)
        {
            NetConfig = SandboxProtocol.CreateNetConfig(),
            PoseOf = static (entities, e) => entities.TryGet(e, out Walker w) ? new Pose(w.Position, 0) : null,
        };
    }

    /// <summary>Call it many times per second.</summary>
    public void Update()
    {
        world.Update();
        if (world.State != RemoteState.Playing) return;
        if (_body is null)
        {
            var fluids = new VoxelFluidSource(world.Voxels, new FluidLevelMap());
            _body = new PredictedBody<Walker, WalkInput>(world, new WalkRules(() => world.Collision, () => fluids));
        }

        for (int due = world.StepsDue(); due > 0; due--) Step(_body);
    }

    private void Step(PredictedBody<Walker, WalkInput> body)
    {
        if (Steps % (TurnSeconds * world.TickRate) == 0)
        {
            _random = (_random * 6364136223846793005UL) + 1442695040888963407UL;
            double angle = (_random >> 33) % 8 * Math.PI / 4;
            _input = new WalkInput(Math.Sin(angle), Math.Cos(angle));
        }

        body.Step(_input);
        if (++Steps % (DigSeconds * world.TickRate) != 0) return;
        Double3 ahead = Position + new Double3(_input.X * 2, -0.5, _input.Z * 2);
        using var dig = new ByteWriter(16);
        SandboxProtocol.WriteCell(dig, ahead.FloorToCell());
        if (world.Send(SandboxProtocol.Dig, dig.WrittenSpan)) Digs++; // A refused dig is left out.
    }
}
