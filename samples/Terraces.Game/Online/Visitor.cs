using System;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Entities.Serialization;
using RedStrata.Net;

namespace Terraces;

/// <summary>A player on a server. There is no body: it is the point of the land that the player looks at.</summary>
public struct Visitor
{
    /// <summary>How the server and the clients talk. Both need the same.</summary>
    public static readonly NetConfig Net = new() { ProtocolId = 0x52535445_54455252UL };

    /// <summary>Port of a server that is given none.</summary>
    public const ushort Port = 27600;

    /// <summary>Metres around the point where the player may work. The server sends about as much land.</summary>
    public const double Reach = 128;

    /// <summary>Metres per second that the point can move, so that nobody makes the server load land all over the world.</summary>
    public const double MaxSpeed = 200;

    public double X, Z;

    /// <summary>1 when there is something to undo.</summary>
    public long CanUndo;

    public readonly Double3 Position => new(X, 0, Z);

    public readonly bool Reaches(int x, int z) => (new Double3(x, 0, z) - Position).LengthSquared <= Reach * Reach;

    /// <summary>All components that a server and its clients need, not frozen yet.</summary>
    public static void Register(ComponentCodecRegistry codecs)
    {
        Buildings.Register(codecs);
        codecs.Register(ComponentCodec<Visitor>.Blittable("terraces:visitor", 1, ComponentCodecFlags.Persistent | ComponentCodecFlags.Replicated));
        codecs.Register(new ComponentCodec<RoadTile>("terraces:roads", 1, ComponentCodecFlags.Replicated, RoadTile.Write, RoadTile.Read));
    }

    /// <summary>The input of a step: where the player looks. The server goes there as fast as it allows.</summary>
    public static void WriteInput(Double3 focus, ByteWriter output)
    {
        output.WriteF64(focus.X);
        output.WriteF64(focus.Z);
    }

    /// <summary>One step towards an input.</summary>
    public void Move(ref ByteReader input, double seconds)
    {
        const double edge = 1e7;
        var way = new Double3(Math.Clamp(input.ReadFiniteF64(), -edge, edge) - X, 0, Math.Clamp(input.ReadFiniteF64(), -edge, edge) - Z);
        double part = way.Length > MaxSpeed * seconds ? MaxSpeed * seconds / way.Length : 1;
        X += way.X * part;
        Z += way.Z * part;
    }
}
