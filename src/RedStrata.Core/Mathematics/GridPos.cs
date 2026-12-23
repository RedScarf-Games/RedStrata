using System;

namespace RedStrata.Core.Mathematics;

/// <summary>Horizontal chunk coordinate (a chunk is a full-height column of cells; its width comes from the world layout).</summary>
public readonly record struct ChunkPos(int X, int Z)
{
    public long Key => MathX.Pack(X, Z);
    public static ChunkPos FromKey(long key) => new(MathX.UnpackX(key), MathX.UnpackZ(key));
    public int ChebyshevDistance(ChunkPos o) => Math.Max(Math.Abs(X - o.X), Math.Abs(Z - o.Z));
    public override string ToString() => $"c[{X},{Z}]";
}

/// <summary>Horizontal region coordinate: the unit of saving, streaming and activity (8 × 8 chunks = 128 m).</summary>
public readonly record struct RegionPos(int X, int Z)
{
    public long Key => MathX.Pack(X, Z);
    public static RegionPos FromKey(long key) => new(MathX.UnpackX(key), MathX.UnpackZ(key));
    public int ChebyshevDistance(RegionPos o) => Math.Max(Math.Abs(X - o.X), Math.Abs(Z - o.Z));
    public override string ToString() => $"r[{X},{Z}]";
}
