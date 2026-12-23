using System;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Physics;
using RedStrata.Physics.Character;

namespace Sandbox.Game;

/// <summary>A player: all that a step of <see cref="WalkRules"/> reads and changes. The server saves it and sends it to the clients.</summary>
public struct Walker
{
    /// <summary>Position of the feet, in metres.</summary>
    public Double3 Position;

    /// <summary>Metres per second.</summary>
    public Double3 Velocity;

    /// <summary>1 on the ground. A whole word, so that the struct has no padding: its bytes are compared.</summary>
    public long OnGround;

    /// <summary>Registers the components of the game, on the server and on the client.</summary>
    public static void Register(ComponentCodecRegistry codecs) => codecs.Register(
        ComponentCodec<Walker>.Blittable("sandbox.walker", 1, ComponentCodecFlags.Persistent | ComponentCodecFlags.Replicated));
}

/// <summary>What a player holds down in one step.</summary>
/// <param name="X">Direction along X, -1 to 1.</param>
/// <param name="Z">Direction along Z, -1 to 1.</param>
/// <param name="Jump">Jumps from the ground.</param>
public readonly record struct WalkInput(double X, double Z, bool Jump = false);

/// <summary>How players move. The server moves them with it, and the client predicts its own player with it.</summary>
/// <param name="collision">Called for each step, because the world may not exist yet.</param>
/// <param name="fluids">As <paramref name="collision"/>.</param>
public sealed class WalkRules(Func<ICollisionSource> collision, Func<IFluidSource> fluids) : IPrediction<Walker, WalkInput>
{
    private readonly CharacterController _controller = new(new CharacterSettings());
    private readonly List<Aabb> _boxes = [];

    /// <inheritdoc />
    public void Write(in WalkInput input, ByteWriter writer)
    {
        writer.WriteU8((byte)(sbyte)Math.Round(input.X * 127));
        writer.WriteU8((byte)(sbyte)Math.Round(input.Z * 127));
        writer.WriteBool(input.Jump);
    }

    /// <inheritdoc />
    public WalkInput Read(ref ByteReader reader) =>
        new((sbyte)reader.ReadU8() / 127.0, (sbyte)reader.ReadU8() / 127.0, reader.ReadBool());

    /// <inheritdoc />
    public void Step(ref Walker state, in WalkInput input, double seconds)
    {
        var body = new CharacterState(state.Position) { Velocity = state.Velocity, OnGround = state.OnGround != 0 };
        _controller.Step(ref body, new CharacterInput(new Double3(input.X, 0, input.Z), input.Jump), seconds, collision(), fluids(), _boxes);
        state = new Walker { Position = body.Position, Velocity = body.Velocity, OnGround = body.OnGround ? 1 : 0 };
    }

    /// <inheritdoc />
    public bool TryRead(EntityWorld entities, Entity self, out Walker state) => entities.TryGet(self, out state);

    /// <inheritdoc />
    public Double3 PositionOf(in Walker state) => state.Position;
}
