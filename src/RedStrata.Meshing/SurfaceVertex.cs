using System;
using System.Runtime.InteropServices;

namespace RedStrata.Meshing;

/// <summary>
/// Vertex of the surface lists, 16 bytes, uploaded as it is (little endian; see VertexFormat.md). Positions are in 1/256 m from
/// the lowest corner of the section, so a section reaches from 0 to 4096. Quads may go a little beyond it.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1, Size = Bytes)]
public readonly struct SurfaceVertex : IEquatable<SurfaceVertex>
{
    /// <summary>Bytes per vertex.</summary>
    public const int Bytes = 16;

    /// <summary>Positions per metre.</summary>
    public const int UnitsPerMetre = 256;

    /// <summary>Largest <see cref="Occlusion"/>: nothing around takes light away.</summary>
    public const int Open = 15;

    private const int EmissiveBit = 0x80;

    // The order is the format.
    private readonly short _x, _y, _z;
    private readonly ushort _layer;
    private readonly sbyte _normalX, _normalY, _normalZ;
    private readonly byte _flags, _light, _tint, _secondLayer, _blend;

    /// <param name="x">Position, <see cref="UnitsPerMetre"/> per metre.</param>
    /// <param name="y">Position.</param>
    /// <param name="z">Position.</param>
    /// <param name="normalX">Normal; its length is 127.</param>
    /// <param name="normalY">Normal.</param>
    /// <param name="normalZ">Normal.</param>
    /// <param name="layer">Layer of the texture array.</param>
    /// <param name="light">Low nibble sky, high nibble block light, 0 to 15 each.</param>
    /// <param name="occlusion">0 is the darkest corner, <see cref="Open"/> an open one.</param>
    /// <param name="tint">Index into the tint palette, 0 to 15.</param>
    /// <param name="secondLayer">Layer that is mixed in.</param>
    /// <param name="blend">Share of the second layer, 0 to 255.</param>
    /// <param name="emissive">Drawn without light.</param>
    public SurfaceVertex(int x, int y, int z, int normalX, int normalY, int normalZ, ushort layer, byte light, int occlusion = Open,
        byte tint = 0, byte secondLayer = 0, byte blend = 0, bool emissive = false)
    {
        (_x, _y, _z) = ((short)x, (short)y, (short)z);
        (_normalX, _normalY, _normalZ) = ((sbyte)normalX, (sbyte)normalY, (sbyte)normalZ);
        _layer = layer;
        _light = light;
        _flags = (byte)(Math.Clamp(occlusion, 0, Open) | (emissive ? EmissiveBit : 0));
        (_tint, _secondLayer, _blend) = (tint, secondLayer, blend);
    }

    public int X => _x;
    public int Y => _y;
    public int Z => _z;
    public int NormalX => _normalX;
    public int NormalY => _normalY;
    public int NormalZ => _normalZ;
    public ushort Layer => _layer;
    public byte Light => _light;
    public int Occlusion => _flags & Open;
    public bool Emissive => (_flags & EmissiveBit) != 0;
    public byte Tint => _tint;
    public byte SecondLayer => _secondLayer;
    public byte Blend => _blend;

    public bool Equals(SurfaceVertex other) =>
        MemoryMarshal.AsBytes(new ReadOnlySpan<SurfaceVertex>(in this)).SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<SurfaceVertex>(in other)));

    public override bool Equals(object? obj) => obj is SurfaceVertex other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_x, _y, _z, _layer, _flags, _light);

    public override string ToString() => $"({_x}, {_y}, {_z}) normal ({_normalX}, {_normalY}, {_normalZ}) layer {_layer} light {_light:X2} occlusion {Occlusion}";
}
