using System.Runtime.InteropServices;

namespace RedStrata.Platform.Win32.Native;

/// <summary>LOGFONTW (92 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct LOGFONTW
{
    public const int FaceNameChars = 32;

    public int Height;
    public int Width;
    public int Escapement;
    public int Orientation;
    public int Weight;
    public byte Italic;
    public byte Underline;
    public byte StrikeOut;
    public byte CharSet;
    public byte OutPrecision;
    public byte ClipPrecision;
    public byte Quality;
    public byte PitchAndFamily;
    public fixed char FaceName[FaceNameChars];
}

/// <summary>TEXTMETRICW (60 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct TEXTMETRICW
{
    public int Height;
    public int Ascent;
    public int Descent;
    public int InternalLeading;
    public int ExternalLeading;
    public int AveCharWidth;
    public int MaxCharWidth;
    public int Weight;
    public int Overhang;
    public int DigitizedAspectX;
    public int DigitizedAspectY;
    public ushort FirstChar;
    public ushort LastChar;
    public ushort DefaultChar;
    public ushort BreakChar;
    public byte Italic;
    public byte Underlined;
    public byte StruckOut;
    public byte PitchAndFamily;
    public byte CharSet;
}

/// <summary>GLYPHMETRICS (20 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GLYPHMETRICS
{
    public uint BlackBoxX;
    public uint BlackBoxY;
    public POINT Origin;
    public short CellIncX;
    public short CellIncY;
}

/// <summary>MAT2: a 2x2 matrix of 16.16 FIXED values, stored as raw integers.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MAT2
{
    public int M11;
    public int M12;
    public int M21;
    public int M22;
}

/// <summary>gdi32 font imports.</summary>
internal static unsafe partial class GdiFonts
{
    internal const uint GgoGray8Bitmap = 6;
    internal const uint GgoGlyphIndex = 0x0080;
    internal const uint GdiError = 0xFFFFFFFF;
    internal const uint GgiMarkNonexistingGlyphs = 1;
    internal const ushort MissingGlyph = 0xFFFF;
    internal const int FixedOne = 0x10000;
    internal const int WeightNormal = 400;
    internal const int WeightBold = 700;
    internal const byte DefaultCharset = 1;
    internal const byte OutTtOnlyPrecis = 7;
    internal const byte AntialiasedQuality = 4;

    [LibraryImport("gdi32.dll", EntryPoint = "CreateCompatibleDC")]
    internal static partial nint CreateCompatibleDC(nint hdc);

    [LibraryImport("gdi32.dll", EntryPoint = "DeleteDC")]
    internal static partial int DeleteDC(nint hdc);

    [LibraryImport("gdi32.dll", EntryPoint = "CreateFontIndirectW")]
    internal static partial nint CreateFontIndirectW(LOGFONTW* font);

    [LibraryImport("gdi32.dll", EntryPoint = "SelectObject")]
    internal static partial nint SelectObject(nint hdc, nint obj);

    [LibraryImport("gdi32.dll", EntryPoint = "DeleteObject")]
    internal static partial int DeleteObject(nint obj);

    [LibraryImport("gdi32.dll", EntryPoint = "GetTextMetricsW")]
    internal static partial int GetTextMetricsW(nint hdc, TEXTMETRICW* metrics);

    [LibraryImport("gdi32.dll", EntryPoint = "GetGlyphIndicesW")]
    internal static partial uint GetGlyphIndicesW(nint hdc, char* text, int count, ushort* indices, uint flags);

    [LibraryImport("gdi32.dll", EntryPoint = "GetGlyphOutlineW")]
    internal static partial uint GetGlyphOutlineW(nint hdc, uint glyph, uint format, GLYPHMETRICS* metrics, uint size, byte* buffer, MAT2* transform);

    [LibraryImport("gdi32.dll", EntryPoint = "EnumFontFamiliesExW")]
    internal static partial int EnumFontFamiliesExW(nint hdc, LOGFONTW* filter, delegate* unmanaged<nint, nint, uint, nint, int> callback, nint param, uint flags);
}
