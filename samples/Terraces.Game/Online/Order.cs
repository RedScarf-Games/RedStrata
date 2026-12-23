using RedStrata.Core.Serialization;

namespace Terraces;

public enum Deed : byte
{
    Begin,
    MoveTo,
    End,
    Build,
    Remove,
    Undo,
}

/// <summary>What a player asks the server to do. The server plays it with the same rules, after checks of its own.</summary>
/// <param name="Deed">A method of <see cref="IVillage"/>.</param>
/// <param name="X">The column, or the lowest one of the building to remove.</param>
/// <param name="Z">As <paramref name="X"/>.</param>
/// <param name="What">The tool or the kind of building.</param>
/// <param name="How">The size of the brush or the quarter turns.</param>
public readonly record struct Order(Deed Deed, int X = 0, int Z = 0, byte What = 0, byte How = 0)
{
    /// <summary>Type of the intent.</summary>
    public const byte Intent = 1;

    public void Write(ByteWriter output)
    {
        output.WriteU8((byte)Deed);
        output.WriteI32(X);
        output.WriteI32(Z);
        output.WriteU8(What);
        output.WriteU8(How);
    }

    /// <exception cref="WireFormatException">It is no order that a client of this game writes.</exception>
    public static Order Read(ref ByteReader input)
    {
        var order = new Order((Deed)input.ReadU8(), input.ReadI32(), input.ReadI32(), input.ReadU8(), input.ReadU8());
        input.ExpectEnd();
        bool good = order.Deed switch
        {
            Deed.Begin => (Tool)order.What is Tool.Dig or Tool.Raise or Tool.Road or Tool.Remove && order.How is >= 1 and <= Brush.MaxSize,
            Deed.Build => order.What < BuildingKind.All.Length && order.How <= 3,
            _ => order.Deed <= Deed.Undo,
        };
        return good ? order : throw new WireFormatException("This is no order.");
    }
}
