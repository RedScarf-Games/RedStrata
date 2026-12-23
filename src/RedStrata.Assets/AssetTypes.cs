using System;

namespace RedStrata.Assets;

/// <summary>Four-character type codes stored in the pack table of contents.</summary>
public static class AssetTypes
{
    public const uint Texture = (uint)'T' | ((uint)'E' << 8) | ((uint)'X' << 16) | ((uint)' ' << 24);
    public const uint VoxelModel = (uint)'V' | ((uint)'X' << 8) | ((uint)'M' << 16) | ((uint)' ' << 24);
    public const uint PcmAudio = (uint)'P' | ((uint)'C' << 8) | ((uint)'M' << 16) | ((uint)' ' << 24);
    public const uint StringTable = (uint)'S' | ((uint)'T' << 8) | ((uint)'R' << 16) | ((uint)' ' << 24);
    public const uint Shader = (uint)'G' | ((uint)'L' << 8) | ((uint)'S' << 16) | ((uint)'L' << 24);
    public const uint Json = (uint)'J' | ((uint)'S' << 8) | ((uint)'O' << 16) | ((uint)'N' << 24);
    public const uint Raw = (uint)'R' | ((uint)'A' << 8) | ((uint)'W' << 16) | ((uint)' ' << 24);
    public const uint Font = (uint)'F' | ((uint)'O' << 8) | ((uint)'N' << 16) | ((uint)'T' << 24);

    public const uint Mesh = (uint)'M' | ((uint)'E' << 8) | ((uint)'S' << 16) | ((uint)'H' << 24);

    /// <summary>Packs a four-character ASCII code (for example "TEX ") into its little-endian value.</summary>
    public static uint FromCode(string code)
    {
        if (code is null || code.Length != 4) throw new ArgumentException("Type codes are exactly four characters.", nameof(code));
        return (uint)code[0] | ((uint)code[1] << 8) | ((uint)code[2] << 16) | ((uint)code[3] << 24);
    }

    /// <summary>Readable form of a type code, for diagnostics.</summary>
    public static string ToCode(uint code) =>
        new([(char)(code & 0xFF), (char)((code >> 8) & 0xFF), (char)((code >> 16) & 0xFF), (char)((code >> 24) & 0xFF)]);
}
