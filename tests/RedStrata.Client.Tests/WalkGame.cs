using System;
using System.Collections.Generic;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Gameplay;
using RedStrata.Physics;
using RedStrata.Physics.Character;
using RedStrata.Server;
using RedStrata.World;

namespace RedStrata.Client.Tests;

/// <summary>State of a walking player as the server replicates it.</summary>
public struct Walker
{
    public double X, Y, Z;
    public double SpeedX, SpeedY, SpeedZ;
    public double Yaw;
    public long OnGround;

    public readonly Double3 Position => new(X, Y, Z);
}

/// <summary>What a player holds down: the direction in 1/65536 turns and two keys.</summary>
public struct WalkInput
{
    public double Yaw;
    public bool Forward;
    public bool Jump;
}

/// <summary>The movement rules, the same object kind on the server and the client.</summary>
internal sealed class WalkRules : IPrediction<Walker, WalkInput>
{
    public const double Speed = 5;

    private readonly CharacterController _controller = new(new CharacterSettings { WalkSpeed = Speed });
    private readonly List<Aabb> _scratch = new();
    private readonly Func<ICollisionSource> _collision;

    public WalkRules(Func<ICollisionSource> collision) => _collision = collision;

    public void Write(in WalkInput input, ByteWriter writer)
    {
        writer.WriteU16((ushort)(int)Math.Round(input.Yaw / Math.Tau * 65536));
        writer.WriteU8((byte)((input.Forward ? 1 : 0) | (input.Jump ? 2 : 0)));
    }

    public WalkInput Read(ref ByteReader reader)
    {
        double yaw = reader.ReadU16() * Math.Tau / 65536;
        byte keys = reader.ReadU8();
        return new WalkInput { Yaw = yaw, Forward = (keys & 1) != 0, Jump = (keys & 2) != 0 };
    }

    public void Step(ref Walker state, in WalkInput input, double seconds)
    {
        double speed = input.Forward ? 1 : 0;
        var move = new Double3(Math.Sin(input.Yaw) * speed, 0, Math.Cos(input.Yaw) * speed);
        var body = new CharacterState(state.Position)
        {
            Velocity = new Double3(state.SpeedX, state.SpeedY, state.SpeedZ),
            OnGround = state.OnGround != 0,
        };
        _controller.Step(ref body, new CharacterInput(move, input.Jump), seconds, _collision(), null, _scratch);
        state = new Walker
        {
            X = body.Position.X, Y = body.Position.Y, Z = body.Position.Z,
            SpeedX = body.Velocity.X, SpeedY = body.Velocity.Y, SpeedZ = body.Velocity.Z,
            Yaw = input.Yaw,
            OnGround = body.OnGround ? 1 : 0,
        };
    }

    public bool TryRead(EntityWorld entities, Entity self, out Walker state) => entities.TryGet(self, out state);

    public Double3 PositionOf(in Walker state) => state.Position;
}

/// <summary>
/// Low hills in steps of half a metre, so walking meets stairs, edges and falls. Smooth ones are uneven, with a cliff here and there.
/// </summary>
internal sealed class Hills(MaterialRegistry materials) : HeightGenerator("test.hills", 1)
{
    private readonly MaterialId _stone = materials.TryGetMaterial("test:stone", out MaterialId stone) ? stone : default;

    protected override Fixed SurfaceAt(ulong seed, int x, int z) => materials.HasSmooth
        ? new((int)(((20 + (Noise.Value2(seed, x / 9.0, z / 9.0) * 3)) * Fixed.UnitsPerMetre) + (Hash64.Mix(Hash64.Mix(seed, x), z) % 120)))
        : new((20 * Fixed.UnitsPerMetre) + ((Math.Abs((x & 31) - 16) / 4) + (Math.Abs((z & 15) - 8) / 4)) * (Fixed.UnitsPerMetre / 2));

    protected override MaterialId BlockAt(ulong seed, int x, int y, int z, int depth) => _stone;
}

/// <summary>Players that walk by input, and an intent that puts a block.</summary>
internal sealed class WalkModule : IGameModule
{
    public const byte PutBlock = 7;

    public static readonly Double3 Spawn = new(8.5, 24, 8.5);

    private WalkRules? _rules;

    public List<Entity> Players { get; } = new();

    public GameServerContext Context { get; private set; } = null!;

    public BlockStateId Block { get; init; }

    public static ComponentCodecRegistry CreateCodecs(bool freeze = true)
    {
        var codecs = new ComponentCodecRegistry();
        Register(codecs);
        if (freeze) codecs.Freeze();
        return codecs;
    }

    private static void Register(ComponentCodecRegistry codecs) =>
        codecs.Register(ComponentCodec<Walker>.Blittable("test.walker", 1, ComponentCodecFlags.Persistent | ComponentCodecFlags.Replicated));

    public void Register(GameServerContext ctx)
    {
        Context = ctx;
        Register(ctx.Codecs);
        _rules = new WalkRules(() => ctx.Collision);
        ctx.PositionOf = e => ctx.Entities.TryGet(e, out Walker w) ? w.Position : Double3.Zero;
        ctx.SpawnPlayer = _ =>
        {
            Entity e = ctx.Entities.Create();
            ctx.Entities.Add(e, new Walker { X = Spawn.X + (Players.Count * 2), Y = Spawn.Y, Z = Spawn.Z });
            Players.Add(e);
            return e;
        };
        ctx.OnInput((player, bytes) =>
        {
            WalkInput input = default; // a player without input stands, and falls
            if (bytes.Length > 0)
            {
                var reader = new ByteReader(bytes);
                input = _rules.Read(ref reader);
                reader.ExpectEnd();
            }

            _rules.Step(ref ctx.Entities.Get<Walker>(player), in input, ctx.World.Simulation.Clock.TickSeconds);
        });
        ctx.OnIntent(PutBlock, (_, payload) =>
        {
            var reader = new ByteReader(payload);
            ctx.Voxels.SetBlock(new Int3(reader.ReadI32(), reader.ReadI32(), reader.ReadI32()), Block);
        });
    }
}
