namespace RedStrata.Fonts;

/// <summary>Bounds on what an untrusted font file can make the reader do.</summary>
internal static class FontLimits
{
    public const int MaxFileBytes = 64 << 20;
    public const int MaxFaces = 1024;
    public const int MaxTables = 512;
    public const int MaxNameLength = 256;

    /// <summary>One CFF dictionary. Real ones are a few hundred bytes.</summary>
    public const int MaxDictBytes = 4096;

    public const int MaxSubroutineDepth = 10;
    public const int MaxCompositeDepth = 8;

    /// <summary>Components of one composite glyph, counted through all levels.</summary>
    public const int MaxComponents = 256;

    /// <summary>Numbers and operators run for one charstring glyph, subroutines included.</summary>
    public const int MaxCharStringOperations = 500_000;

    public const int MaxPoints = 32768;
    public const int MaxContours = 4096;

    /// <summary>Straight pieces of a flattened glyph. Glyphs of real fonts stay near 5000 even at the largest size.</summary>
    public const int MaxEdges = 8192;

    /// <summary>
    /// Pixels that all pieces of a glyph cross together, which is the work of drawing it. Glyphs of real fonts stay
    /// below 40 thousand even at the largest size.
    /// </summary>
    public const int MaxEdgePixels = 1 << 19;

    public const int MaxBitmapSide = 512;
    public const int MinPixelSize = 1;
    public const int MaxPixelSize = 512;

    /// <summary>Largest coordinate of an outline, in font units. Real glyphs stay within a few em.</summary>
    public const double MaxCoordinate = 1 << 20;
}
