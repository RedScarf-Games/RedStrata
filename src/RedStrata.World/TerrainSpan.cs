using System;
using RedStrata.Core.Mathematics;

namespace RedStrata.World;

/// <summary>
/// One vertical terrain span packed into 64 bits: bits 0-15 top (exclusive), 16-31 bottom (inclusive),
/// 32-47 material, 48-63 fluid. The height of a partly filled top cell is kept beside them.
/// </summary>
public readonly struct TerrainSpan : IEquatable<TerrainSpan>
{
    /// <summary>Y values are stored biased by 32768 so negative (below-zero) heights fit 16 bits.</summary>
    public const int Bias = 32768;
    public const int MinY = -32768;
    public const int MaxTop = 32767;

    public readonly ulong Raw;

    public TerrainSpan(ulong raw) => Raw = raw;

    /// <param name="raw">See <see cref="Raw"/>.</param>
    /// <param name="fill">See <see cref="Fill"/>.</param>
    public TerrainSpan(ulong raw, byte fill)
    {
        Raw = raw;
        Fill = fill;
    }

    /// <summary>
    /// Height of the land in the top cell in 1/256 m; 0 means that the cell is full. Only the open top of a
    /// <see cref="MaterialFlags.Layered"/> material keeps one: writing it for other land, or under land, stores 0.
    /// </summary>
    public byte Fill { get; }

    /// <summary>Height of the real top: <see cref="Top"/>, or inside the top cell when that is partly filled.</summary>
    public Fixed Surface => Fill == 0 ? Fixed.FromCells(Top) : new Fixed((Top - 1) * Fixed.UnitsPerMetre + Fill);

    /// <summary>The same span with another height of its top cell.</summary>
    public TerrainSpan WithFill(byte fill) => new(Raw, fill);

    public static TerrainSpan Make(int bottom, int top, MaterialId material, MaterialId fluid)
    {
        if (bottom < MinY || top > MaxTop || bottom >= top)
            throw new ArgumentOutOfRangeException(nameof(bottom), $"Invalid span [{bottom}, {top}).");
        ulong raw = (ulong)(uint)(top + Bias)
                    | ((ulong)(uint)(bottom + Bias) << 16)
                    | ((ulong)material.Value << 32)
                    | ((ulong)fluid.Value << 48);
        return new TerrainSpan(raw);
    }

    public int Top => (int)(Raw & 0xFFFF) - Bias;
    public int Bottom => (int)((Raw >> 16) & 0xFFFF) - Bias;
    public MaterialId Material => new((ushort)((Raw >> 32) & 0xFFFF));
    public MaterialId Fluid => new((ushort)((Raw >> 48) & 0xFFFF));
    public int Height => Top - Bottom;

    public bool Contains(int y) => y >= Bottom && y < Top;

    public bool Equals(TerrainSpan other) => Raw == other.Raw && Fill == other.Fill;
    public override bool Equals(object? obj) => obj is TerrainSpan s && Equals(s);
    public override int GetHashCode() => Raw.GetHashCode() ^ Fill;
    public override string ToString() => $"[{Bottom},{Top}) {Material}/{Fluid}" + (Fill == 0 ? "" : $" fill {Fill}");
}
