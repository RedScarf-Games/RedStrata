using System;

namespace RedStrata.Fonts;

/// <summary>Working memory for reading outlines. One per thread; fonts themselves stay immutable.</summary>
internal sealed class GlyphScratch
{
    public readonly GlyphPath Path = new();

    /// <summary>Argument stack of the charstring interpreter.</summary>
    public readonly double[] Stack = new double[96];

    /// <summary>The 'put' and 'get' storage of the charstring interpreter.</summary>
    public readonly double[] Transient = new double[32];

    private TrueTypePoint[] _points = new TrueTypePoint[64];

    public int PointCount { get; set; }

    public Span<TrueTypePoint> Points => _points.AsSpan(0, PointCount);

    public void AddPoint(in TrueTypePoint point)
    {
        if (PointCount == _points.Length)
        {
            if (PointCount >= FontLimits.MaxPoints)
            {
                throw new FontFormatException("A glyph has too many points.");
            }

            Array.Resize(ref _points, _points.Length * 2);
        }

        _points[PointCount++] = point;
    }

    /// <summary>Shifts all points sideways.</summary>
    public void MovePoints(double x)
    {
        foreach (ref TrueTypePoint point in Points)
        {
            point.X += x;
        }
    }
}

/// <summary>A point of a 'glyf' outline, after the transforms of its composite parents.</summary>
internal record struct TrueTypePoint(double X, double Y, bool OnCurve, bool EndsContour);
