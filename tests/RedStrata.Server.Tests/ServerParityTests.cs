using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Gameplay;
using RedStrata.Simulation;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Server.Tests;

/// <summary>
/// The same game rules and commands run in a local <see cref="GameWorld"/> and inside a <see cref="GameServer"/>, where they
/// arrive as bytes from two clients. Both must end with the same terrain and the same player positions.
/// </summary>
public static class ServerParityTests
{
    private const byte MoveType = 0x10;
    private const byte DigType = 0x11;
    private const byte BuildType = 0x12;
    private const int StepsPerSecond = 20;

    private readonly record struct Move(MoveInput Input, bool Run) : IIntent;
    private readonly record struct Dig(double Yaw, double Pitch) : IIntent;
    private readonly record struct Build(double Yaw, double Pitch, ushort Block) : IIntent;

    /// <summary>One command as a rule saw it arrive: the tick it ran in, its player and its bytes without the type.</summary>
    private readonly record struct Command(ulong Tick, int Player, byte Type, byte[] Body);

    /// <summary>Uneven ground, so that walking, digging and building meet slopes and ledges.</summary>
    private sealed class Hills(MaterialId stone) : HeightGenerator("parity:hills", 1)
    {
        protected override int HeightAt(ulong seed, int x, int z) => 20 + (int)(Noise.Fbm2(seed, x / 24.0, z / 24.0, octaves: 3) * 10);
        protected override MaterialId BlockAt(ulong seed, int x, int y, int z, int depth) => stone;
    }

    /// <summary>The rules of the test game. They know a <see cref="GameWorld"/>, not who hosts it.</summary>
    private sealed class Rules(GameWorld world) : ISystem
    {
        private readonly SortedDictionary<int, (Player Body, Move Wish)> _players = new();

        public string Name => "parity.rules";
        public SimPhase Phase => SimPhase.Gameplay;
        public int Edits { get; private set; }

        /// <summary>Steps in which a player went down in a fluid because of its command.</summary>
        public int Dives { get; private set; }
        public IEnumerable<(Player Body, Move Wish)> Players => _players.Values;

        public static Rules Add(GameWorld world)
        {
            IntentHub intents = world.Hosted.Simulation.Intents;
            intents.Register<Move>();
            intents.Register<Dig>();
            intents.Register<Build>(static (in Build b) => b.Block == 0 ? "air" : null);
            var rules = new Rules(world);
            world.Hosted.Simulation.Scheduler.Add(rules);
            return rules;
        }

        public void Run(in TickContext ctx)
        {
            ReadOnlySpan<Move> moves = ctx.Intents.Accepted<Move>();
            ReadOnlySpan<int> movers = ctx.Intents.AcceptedSources<Move>();
            for (int i = 0; i < moves.Length; i++) _players[movers[i]] = (PlayerOf(movers[i]), moves[i]);
            foreach ((Player body, Move wish) in _players.Values)
            {
                body.Step(wish.Input, wish.Run ? 7 : 4.3, ctx.Dt);
                if (wish.Input.Down && body.InFluid && body.Velocity.Y < 0) Dives++;
            }

            ReadOnlySpan<Dig> digs = ctx.Intents.Accepted<Dig>();
            ReadOnlySpan<int> diggers = ctx.Intents.AcceptedSources<Dig>();
            for (int i = 0; i < digs.Length; i++)
            {
                if (world.TryDig(Aim(PlayerOf(diggers[i]), digs[i].Yaw, digs[i].Pitch), out _)) Edits++;
            }

            ReadOnlySpan<Build> builds = ctx.Intents.Accepted<Build>();
            ReadOnlySpan<int> builders = ctx.Intents.AcceptedSources<Build>();
            for (int i = 0; i < builds.Length; i++)
            {
                Player builder = PlayerOf(builders[i]);
                if (world.TryBuild(Aim(builder, builds[i].Yaw, builds[i].Pitch), new MaterialId(builds[i].Block), builder.Body)) Edits++;
            }
        }

        private RaycastHit Aim(Player player, double yaw, double pitch)
        {
            player.Yaw = yaw;
            player.Pitch = pitch;
            return world.Raycast(player.Eye, player.LookDirection, 6);
        }

        private Player PlayerOf(int number)
        {
            if (_players.TryGetValue(number, out (Player Body, Move Wish) known)) return known.Body;
            Double3 spawn = world.FindSpawn(number * 3, 0);
            FillPool(spawn.FloorToCell(), number);
            var player = new Player(world, spawn - new Double3(0, 2, 0));
            _players.Add(number, (player, default));
            return player;
        }

        /// <summary>A pool under the spawn point, of the fluid layer for odd players and of a fluid material for even ones.</summary>
        private void FillPool(Int3 top, int number)
        {
            Assert.True(world.Voxels.Materials.TryGetMaterial("parity:water", out MaterialId water));
            for (int x = -1; x <= 1; x++)
            {
                for (int z = -3; z <= 3; z++)
                {
                    for (int y = 1; y <= 6; y++)
                    {
                        world.Voxels.SetSpan(top + new Int3(x, -y, z), number % 2 == 0 ? water : MaterialId.Air, number % 2 == 0 ? MaterialId.Air : water);
                    }
                }
            }
        }
    }

    private static void Submit(GameWorld world, int player, byte type, ReadOnlySpan<byte> body)
    {
        var reader = new ByteReader(body);
        switch (type)
        {
            case MoveType:
                var input = new MoveInput(reader.ReadF64(), reader.ReadF64(), reader.ReadF64(), reader.ReadBool()) { Down = reader.ReadBool() };
                world.Submit(new Move(input, reader.ReadBool()), player);
                break;
            case DigType:
                world.Submit(new Dig(reader.ReadF64(), reader.ReadF64()), player);
                break;
            default:
                world.Submit(new Build(reader.ReadF64(), reader.ReadF64(), reader.ReadU16()), player);
                break;
        }

        reader.ExpectEnd();
    }

    /// <summary>Registers the rules on the server and records when each command arrived.</summary>
    private sealed class RulesModule : IGameModule
    {
        public GameWorld? World { get; private set; }
        public Rules? Rules { get; private set; }
        public List<Command> Arrived { get; } = [];

        public void Register(GameServerContext ctx)
        {
            GameWorld world = GameWorld.Attach(ctx.World);
            World = world;
            Rules = Rules.Add(world);
            var numbers = new Dictionary<RedStrata.Entities.Entity, int>();
            foreach (byte type in new[] { MoveType, DigType, BuildType })
            {
                ctx.OnIntent(type, (entity, bytes) =>
                {
                    if (!numbers.TryGetValue(entity, out int number)) numbers.Add(entity, number = numbers.Count + 1);
                    Submit(world, number, type, bytes);
                    Arrived.Add(new Command(world.Hosted.Simulation.Clock.TickNumber, number, type, bytes.ToArray()));
                });
            }
        }
    }

    private static GameWorldOptions Options(string root)
    {
        var blocks = new BlockSet();
        MaterialId stone = blocks.Add("parity:stone", 0x808080);
        blocks.Add("parity:brick", 0xB04030);
        blocks.Add("parity:water", 0x3060C0, MaterialFlags.Fluid);
        return new GameWorldOptions(root, 77, blocks.Registry, new Hills(stone)) { ViewRadius = 2, StepsPerSecond = StepsPerSecond };
    }

    [Test]
    public static void SameRulesAndCommandsGiveTheSameWorldLocallyAndOnAServer()
    {
        string serverRoot = ServerGameRig.NewRoot();
        string localRoot = ServerGameRig.NewRoot();
        try
        {
            var module = new RulesModule();
            ulong ticks;
            ulong serverTerrain;
            var serverPlayers = new List<(Double3 Feet, Double3 Velocity)>();
            int serverEdits;
            int serverDives;
            using (var server = new ServerGameHarness(extraModules: [module],
                world: Options(serverRoot).ToHostedOptions()))
            {
                ServerGameClient[] clients = [server.AddClient("alice", 5000), server.AddClient("bob", 5001)];
                foreach (ServerGameClient client in clients) ServerGameTests.JoinUntilReady(server, client);

                const int count = 240;
                using var writer = new ByteWriter();
                for (int i = 0; i < count; i++)
                {
                    writer.Reset();
                    WriteCommand(writer, i);
                    Assert.True(clients[i % 2].SendIntent(writer.WrittenSpan), "command " + i + " was not sent");
                    if (i % 3 == 2) server.Step(2); // several commands per step, and steps without any
                }

                for (int i = 0; i < 300 && module.Arrived.Count < count; i++) server.Step();
                server.Step(StepsPerSecond);
                Assert.Equal(count, module.Arrived.Count);
                ticks = module.World!.Hosted.Simulation.Clock.TickNumber;
                serverTerrain = TerrainHash(module.World);
                serverEdits = module.Rules!.Edits;
                serverDives = module.Rules.Dives;
                foreach ((Player body, _) in module.Rules.Players) serverPlayers.Add((body.Feet, body.Velocity));
            }

            using GameWorld local = GameWorld.Open(Options(localRoot));
            Rules rules = Rules.Add(local);
            ulong untouched = TerrainHash(local);
            int next = 0;
            for (ulong tick = 0; tick < ticks; tick++)
            {
                for (; next < module.Arrived.Count && module.Arrived[next].Tick == tick; next++)
                {
                    Command c = module.Arrived[next];
                    Submit(local, c.Player, c.Type, c.Body);
                }

                // The local world also has the terrain cache of a view; it must not change any result.
                for (int i = 0; i < 25; i++) local.Voxels.Terrain!.Request((i % 5) - 2, (i / 5) - 2);
                local.Voxels.Terrain!.Pump();
                local.Step(Double3.Zero);
            }

            Assert.Equal(module.Arrived.Count, next);
            Assert.True(serverEdits > 40, "only " + serverEdits + " edits; the comparison would show little");
            Assert.NotEqual(untouched, serverTerrain);
            Assert.Equal(serverEdits, rules.Edits);
            Assert.True(serverDives > 20, "only " + serverDives + " steps of diving; the comparison would show little");
            Assert.Equal(serverDives, rules.Dives);
            Assert.Equal(serverTerrain, TerrainHash(local));
            var localPlayers = new List<(Double3 Feet, Double3 Velocity)>();
            foreach ((Player body, _) in rules.Players) localPlayers.Add((body.Feet, body.Velocity));
            Assert.Equal(2, localPlayers.Count);
            Assert.SequenceEqual(serverPlayers, localPlayers); // exact, to the last bit
            Assert.True((localPlayers[0].Feet - localPlayers[1].Feet).Length > 1, "both players moved on their own");
        }
        finally
        {
            Directory.Delete(serverRoot, recursive: true);
            Directory.Delete(localRoot, recursive: true);
        }
    }

    [Test]
    public static void ContextWorldIsTheHostedWorldAndOutlivesTheFacade()
    {
        var module = new RulesModule();
        using var server = new ServerGameHarness(extraModules: [module]);
        Assert.True(ReferenceEquals(server.Server.Context.World, module.World!.Hosted));
        Assert.True(ReferenceEquals(server.Server.Context.Voxels, module.World.Voxels));
        Assert.Throws<InvalidOperationException>(() => module.World.Step(Double3.Zero));
        Assert.Throws<InvalidOperationException>(() => module.World.Save());
        module.World.Dispose();
        ulong before = module.World.Hosted.Simulation.Clock.TickNumber;
        server.Step(3);
        Assert.Equal(before + 3, module.World.Hosted.Simulation.Clock.TickNumber);
    }

    /// <summary>Writes command <paramref name="i"/> of the script: mostly walking, with digging and building all around.</summary>
    private static void WriteCommand(ByteWriter writer, int i)
    {
        double yaw = Hash64.Mix(5, i) % 628 / 100.0;
        double pitch = -0.3 - Hash64.Mix(6, i) % 120 / 100.0;
        switch (i % 6)
        {
            case 0 or 1:
                writer.WriteU8(MoveType);
                writer.WriteF64(i < 40 ? 0 : 1); // stay in the pool at first
                writer.WriteF64(i < 40 ? 0 : Hash64.Mix(7, i) % 3 - 1.0);
                writer.WriteF64(yaw);
                writer.WriteBool(i % 4 == 0 && i % 24 != 0 || i is >= 20 and < 30);
                writer.WriteBool(i < 20 || i % 24 == 0);
                writer.WriteBool(i % 12 < 6);
                break;
            case 2 or 3:
                writer.WriteU8(DigType);
                writer.WriteF64(yaw);
                writer.WriteF64(pitch);
                break;
            default:
                writer.WriteU8(BuildType);
                writer.WriteF64(yaw);
                writer.WriteF64(pitch);
                writer.WriteU16((ushort)(Hash64.Mix(8, i) % 4)); // 0 is rejected by the validator, 3 is unknown
                break;
        }
    }

    private static ulong TerrainHash(GameWorld world)
    {
        ulong hash = 0;
        for (int x = -64; x < 64; x++)
        {
            for (int z = -64; z < 64; z++)
            {
                for (int y = 0; y < 48; y++) hash = Hash64.Mix(hash, world.Voxels.Cell(new Int3(x, y, z)).Material.Value);
            }
        }

        return hash;
    }
}
