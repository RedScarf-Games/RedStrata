using System;

namespace RedStrata.Fonts;

/// <summary>An affine map: x' = A x + C y + E, y' = B x + D y + F.</summary>
internal readonly record struct Affine(double A, double B, double C, double D, double E, double F)
{
    public static Affine Identity => new(1, 0, 0, 1, 0, 0);

    public double X(double x, double y) => (A * x) + (C * y) + E;

    public double Y(double x, double y) => (B * x) + (D * y) + F;

    /// <summary>The map that applies <paramref name="inner"/> first and this one after it.</summary>
    public Affine After(in Affine inner) => new(
        (A * inner.A) + (C * inner.B),
        (B * inner.A) + (D * inner.B),
        (A * inner.C) + (C * inner.D),
        (B * inner.C) + (D * inner.D),
        X(inner.E, inner.F),
        Y(inner.E, inner.F));
}

internal enum PathVerb : byte
{
    Move,
    Line,
    Quadratic,
    Cubic,
}

/// <summary>
/// The outline of one glyph in font units, y up. Every contour starts with <see cref="PathVerb.Move"/> and is closed
/// implicitly. The buffers are reused from glyph to glyph.
/// </summary>
internal sealed class GlyphPath
{
    private PathVerb[] _verbs = new PathVerb[64];
    private double[] _coordinates = new double[256];
    private int _verbCount;
    private int _coordinateCount;
    private int _contourCount;

    public ReadOnlySpan<PathVerb> Verbs => _verbs.AsSpan(0, _verbCount);

    /// <summary>Pairs of x and y: one for a move or line, two for a quadratic, three for a cubic.</summary>
    public ReadOnlySpan<double> Coordinates => _coordinates.AsSpan(0, _coordinateCount);

    public void Clear()
    {
        _verbCount = 0;
        _coordinateCount = 0;
        _contourCount = 0;
    }

    public void Move(double x, double y)
    {
        if (++_contourCount > FontLimits.MaxContours)
        {
            throw new FontFormatException("A glyph has too many contours.");
        }

        Add(PathVerb.Move);
        Add(x, y);
    }

    public void Line(double x, double y)
    {
        Add(PathVerb.Line);
        Add(x, y);
    }

    public void Quadratic(double x1, double y1, double x, double y)
    {
        Add(PathVerb.Quadratic);
        Add(x1, y1);
        Add(x, y);
    }

    public void Cubic(double x1, double y1, double x2, double y2, double x, double y)
    {
        Add(PathVerb.Cubic);
        Add(x1, y1);
        Add(x2, y2);
        Add(x, y);
    }

    private void Add(PathVerb verb)
    {
        if (_verbCount == _verbs.Length)
        {
            if (_verbCount >= FontLimits.MaxPoints)
            {
                throw new FontFormatException("A glyph has too many points.");
            }

            Array.Resize(ref _verbs, _verbs.Length * 2);
        }

        _verbs[_verbCount++] = verb;
    }

    private void Add(double x, double y)
    {
        // Written so that NaN fails too.
        if (!(Math.Abs(x) <= FontLimits.MaxCoordinate && Math.Abs(y) <= FontLimits.MaxCoordinate))
        {
            throw new FontFormatException("A glyph has a coordinate out of range.");
        }

        if (_coordinateCount + 2 > _coordinates.Length)
        {
            Array.Resize(ref _coordinates, _coordinates.Length * 2);
        }

        _coordinates[_coordinateCount++] = x;
        _coordinates[_coordinateCount++] = y;
    }
}
