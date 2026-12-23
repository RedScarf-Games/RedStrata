using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;
using RedStrata.Net;

namespace Sandbox.Game;

/// <summary>What the server and the clients agree on. <see cref="SandboxModule"/> reads the intents.</summary>
public static class SandboxProtocol
{
    /// <summary>Protocol id of the game, the same on the server and the clients.</summary>
    public const ulong Id = 0x52454453_43415201UL;

    /// <summary>Transport settings, the same for the server and the clients.</summary>
    public static NetConfig CreateNetConfig() => new() { ProtocolId = Id };

    /// <summary>Intent: dig a cell. The body is the cell, see <see cref="WriteCell"/>.</summary>
    public const byte Dig = 2;

    /// <summary>Intent: put a material into an empty cell. The body is the cell and the material id, a U16.</summary>
    public const byte Place = 3;

    /// <summary>Writes the cell of an intent.</summary>
    public static void WriteCell(ByteWriter body, Int3 cell)
    {
        body.WriteI32(cell.X);
        body.WriteI32(cell.Y);
        body.WriteI32(cell.Z);
    }

    internal static Int3 ReadCell(ref ByteReader reader) => new(reader.ReadI32(), reader.ReadI32(), reader.ReadI32());
}
