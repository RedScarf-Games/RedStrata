namespace RedStrata.Entities;

/// <summary>Fixed-capacity block of one archetype's entities, stored column by column (SoA).</summary>
public sealed class Chunk
{
    /// <summary>Byte budget per chunk; capacity = budget / row size.</summary>
    public const int TargetBytes = 16 * 1024;

    /// <summary>Position of the chunk in its archetype's chunk list.</summary>
    public readonly int Index;

    /// <summary>Maximum rows.</summary>
    public readonly int Capacity;

    /// <summary>Entity handle per row.</summary>
    public readonly Entity[] Entities;

    /// <summary>One byte column per component, in archetype column order. Each holds Capacity values.</summary>
    public readonly byte[][] Columns;

    /// <summary>World version of the last write, per column.</summary>
    public readonly long[] Versions;

    /// <summary>Rows in use; rows [0, Count) are live.</summary>
    public int Count;

    internal Chunk(int index, int[] sizes, int capacity)
    {
        Index = index;
        Capacity = capacity;
        Entities = new Entity[capacity];
        Columns = new byte[sizes.Length][];
        Versions = new long[sizes.Length];
        for (int i = 0; i < sizes.Length; i++)
        {
            Columns[i] = new byte[capacity * sizes[i]];
        }
    }
}
