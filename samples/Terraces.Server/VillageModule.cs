using System;
using System.Collections.Generic;
using RedStrata.Assets;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Gameplay;
using RedStrata.Net.Security;
using RedStrata.Server;
using RedStrata.Simulation;

namespace Terraces.Server;

/// <summary>
/// The game on a server. It plays the orders of the players with the rules of the offline game, <see cref="Village"/>, after it has checked
/// what a player may do at all.
/// </summary>
public sealed class VillageModule(Land land, AssetPack pack) : IGameModule, ISystem
{
    /// <summary>
    /// Columns that a player can work on in a second. A brush of the largest size gets 100 m far with it. The players may save up one second.
    /// </summary>
    private const int WorkPerSecond = 25_600;

    /// <summary>Memory for the undo of one player, enough for about 20 000 columns.</summary>
    private const int UndoBytes = 4 * 1024 * 1024;

    private sealed class Player(Village village)
    {
        public readonly Village Village = village;
        public double Work = WorkPerSecond;
        public Int3 At;
        public int Size;
    }

    private readonly Dictionary<Entity, Player> _players = [];
    private GameServerContext _server = null!;
    private Village _village = null!;
    private Broadcast _broadcast = null!;

    /// <summary>Orders that were refused because they were too far away or too much work.</summary>
    public long Refused { get; private set; }

    /// <summary>What is on the land.</summary>
    public Village Village => _village;

    string ISystem.Name => "terraces.village";

    SimPhase ISystem.Phase => SimPhase.World;

    /// <summary>The options of a server for the world in a directory.</summary>
    /// <param name="smooth">The ground has slopes instead of steps. The clients need the same.</param>
    public static GameServerOptions Options(string directory, ISigningKey key, bool smooth, out Land land) => new()
    {
        Name = "Terraces",
        HostedWorld = Land.OpenOnServer(directory, smooth, out land),
        ContentHash = land.Key.Hash, // The server compares the materials by itself.
        NetConfig = Visitor.Net,
        IdentityKey = key,
        Crypto = BclCryptoProvider.Instance,
        LanDiscovery = false,
        AutosaveSeconds = 60,
        InterestRadius = 200, // Up to the corners of the land that a client has.
        NearestK = 256, // Buildings and road tiles. They cost nothing while they stay as they are.
    };

    public void Register(GameServerContext ctx)
    {
        _server = ctx;
        Visitor.Register(ctx.Codecs);
        _village = new Village(GameWorld.Attach(ctx.World), land, pack);
        _broadcast = new Broadcast(ctx, land.Roads);
        ctx.AddSystem(this);
        ctx.SpawnPlayer = _ =>
        {
            Entity entity = ctx.Entities.Create();
            ctx.Entities.Add(entity, new Visitor());
            _players.Add(entity, new Player(new Village(_village, UndoBytes)));
            return entity;
        };
        ctx.PlayerLeft += entity => _players.Remove(entity);
        ctx.OnInput((entity, bytes) =>
        {
            if (bytes.IsEmpty) return;
            var input = new ByteReader(bytes);
            ctx.Entities.Get<Visitor>(entity).Move(ref input, ctx.World.Simulation.Clock.TickSeconds);
        });
        ctx.OnIntent(Order.Intent, (entity, bytes) =>
        {
            var input = new ByteReader(bytes);
            Order order = Order.Read(ref input); // Throws at a wrong one, which the server counts and drops.
            if (!TryPlay(order, ctx.Entities.Get<Visitor>(entity), _players[entity])) Refused++;
        });
    }

    void ISystem.Run(in TickContext context)
    {
        foreach ((Entity entity, Player player) in _players)
        {
            player.Work = Math.Min(player.Work + (WorkPerSecond * context.Dt), WorkPerSecond);
            context.Entities.Get<Visitor>(entity).CanUndo = player.Village.CanUndo ? 1 : 0;
        }

        _broadcast.Update();
    }

    private bool TryPlay(Order order, Visitor visitor, Player player)
    {
        Village village = player.Village;
        if (order.Deed is not (Deed.End or Deed.Undo) && !visitor.Reaches(order.X, order.Z)) return false;
        switch (order.Deed)
        {
            case Deed.Begin:
                village.End();
                if (!TryWork(player, order.How * order.How)) return false;
                (player.At, player.Size) = (new Int3(order.X, 0, order.Z), order.How);
                village.Begin((Tool)order.What, order.X, order.Z, order.How);
                return true;
            case Deed.MoveTo:
                long steps = Math.Max(Math.Abs(order.X - player.At.X), Math.Abs(order.Z - player.At.Z));
                if (!TryWork(player, steps * player.Size * player.Size))
                {
                    village.End();
                    return false;
                }

                player.At = new Int3(order.X, 0, order.Z);
                village.MoveTo(order.X, order.Z);
                return true;
            case Deed.End:
                village.End();
                return true;
            case Deed.Build:
                if (!TryWork(player, WorkPerSecond / 20)) return false;
                if (village.Plan(order.What, order.X, order.Z, order.How, out Building plan) == Refusal.None) village.Build(plan);
                return true;
            case Deed.Remove:
                if (_village.Buildings.TryGet((ulong)MathX.Pack(order.X, order.Z), out Building building)) village.Remove(building);
                return true;
            default:
                if (!TryWork(player, WorkPerSecond / 5)) return false;
                village.Undo();
                return true;
        }
    }

    private static bool TryWork(Player player, long columns)
    {
        if (columns > player.Work) return false;
        player.Work -= columns;
        return true;
    }
}
