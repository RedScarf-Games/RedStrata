using System.Runtime.InteropServices;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Replication;

namespace RedStrata.Replication.Tests;

/// <summary>Replicated position component.</summary>
public struct Pos
{
    public double X;
    public double Y;
    public double Z;
}

/// <summary>Replicated health component.</summary>
public struct Hp
{
    public int Value;
}

/// <summary>Owner-only inventory component.</summary>
public struct Inventory
{
    public int Value;
}

/// <summary>Large replicated component.</summary>
[StructLayout(LayoutKind.Sequential, Size = 400)]
public struct Big
{
    public int Value;
}

[StructLayout(LayoutKind.Sequential, Size = 500)]
public struct Part500
{
    public int Value;
}

[StructLayout(LayoutKind.Sequential, Size = 350)]
public struct Part350
{
    public int Value;
}

[StructLayout(LayoutKind.Sequential, Size = 200)]
public struct Part200
{
    public int Value;
}

/// <summary>Replicated component above the size limit of the wire.</summary>
[StructLayout(LayoutKind.Sequential, Size = 5000)]
public struct Huge
{
    public int Value;
}

/// <summary>Server side fixture: frozen codec registry, world and replicator.</summary>
internal sealed class ReplServer
{
    public ReplServer(ReplicationOptions options)
    {
        Registry = new ComponentCodecRegistry();
        Registry.Register(ComponentCodec<Pos>.Blittable("repl.pos", 1, ComponentCodecFlags.Replicated));
        Registry.Register(ComponentCodec<Hp>.Blittable("repl.hp", 1, ComponentCodecFlags.Replicated));
        Registry.Register(ComponentCodec<Inventory>.Blittable("repl.inv", 1, ComponentCodecFlags.Replicated | ComponentCodecFlags.OwnerOnly));
        Registry.Register(ComponentCodec<Big>.Blittable("repl.big", 1, ComponentCodecFlags.Replicated));
        Registry.Register(ComponentCodec<Huge>.Blittable("repl.huge", 1, ComponentCodecFlags.Replicated));
        Registry.Register(ComponentCodec<Part500>.Blittable("repl.part500", 1, ComponentCodecFlags.Replicated));
        Registry.Register(ComponentCodec<Part350>.Blittable("repl.part350", 1, ComponentCodecFlags.Replicated));
        Registry.Register(ComponentCodec<Part200>.Blittable("repl.part200", 1, ComponentCodecFlags.Replicated));
        Registry.Freeze();
        World = new EntityWorld();
        Replicator = new EntityReplicator(Registry, World, PositionOf, options);
    }

    public ComponentCodecRegistry Registry { get; }

    public EntityWorld World { get; }

    public EntityReplicator Replicator { get; }

    private Double3 PositionOf(Entity entity)
    {
        // Entities without Pos (for example zero-component entities) sit at the origin.
        if (!World.TryGet<Pos>(entity, out Pos p)) return new Double3(0.0, 0.0, 0.0);
        return new Double3(p.X, p.Y, p.Z);
    }

    /// <summary>Spawns a replicated entity at the given position and assigns it a NetId.</summary>
    public Entity Spawn(double x, double y, double z, int hp)
    {
        Entity e = World.Create();
        World.Add(e, new Pos { X = x, Y = y, Z = z });
        World.Add(e, new Hp { Value = hp });
        Replicator.AssignNetId(e);
        return e;
    }

    public uint NetIdOf(Entity entity) => World.Get<NetId>(entity).Value;

    /// <summary>Runs Tick then Build for a view and returns the snapshot id and packet bytes.</summary>
    public (long Id, byte[] Bytes) Frame(ClientView view)
    {
        using ByteWriter writer = new ByteWriter(65536);
        long id = Replicator.Build(view, writer);
        return (id, writer.ToArray());
    }
}

/// <summary>Client side fixture: a mirror and the server view it acknowledges through.</summary>
internal sealed class ReplClient
{
    public ReplClient(ComponentCodecRegistry registry)
    {
        Mirror = new EntityMirror(registry, new EntityWorld());
        View = new ClientView();
    }

    public EntityMirror Mirror { get; }

    public ClientView View { get; }

    /// <summary>Applies a packet and acknowledges it on the view.</summary>
    public ReplicationApplyResult Receive(byte[] packet)
    {
        ReplicationApplyResult result = Mirror.Apply(packet);
        View.Acknowledge(Mirror.LastApplied, Mirror.AppliedBefore);
        return result;
    }
}

/// <summary>Deterministic linear congruential generator (no System.Random).</summary>
internal static class ReplRng
{
    public static ulong Next(ref ulong state)
    {
        state = state * 6364136223846793005UL + 1442695040888963407UL;
        return state >> 11;
    }
}
