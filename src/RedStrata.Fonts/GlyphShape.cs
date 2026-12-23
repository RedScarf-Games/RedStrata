using System;

namespace RedStrata.Fonts;

/// <summary>
/// One glyph in pixels: its outline flattened to straight edges, the box around it, and the exact area that the edges
/// cover in each pixel (nonzero winding). The buffers are reused from glyph to glyph. Where contours overlap, the signed
/// areas are added up within a pixel, so an edge pixel of the overlap can get the wrong coverage.
/// </summary>
internal sealed class GlyphShape
{
    /// <summary>Largest distance of a flattened curve from the real one, in pixels.</summary>
    private const double Tolerance = 0.03;
    private const int MaxSegmentsPerCurve = 256;

    /// <summary>A box side this close to a pixel boundary does not open another pixel.</summary>
    private const double Snap = 1e-6;

    /// <summary>Four numbers per edge: x0, y0, x1, y1; y down, from the pen on the baseline.</summary>
    private double[] _edges = new double[1024];
    private int _edgeCount;
    private double _edgePixels;

    /// <summary>Signed area that edges add to each pixel and to all pixels right of it.</summary>
    private double[] _cells = [];

    private double _minX;
    private double _minY;
    private double _maxX;
    private double _maxY;
    private double _x;
    private double _y;
    private double _startX;
    private double _startY;

    public int Left { get; private set; }

    /// <summary>Top row relative to the baseline, y down.</summary>
    public int Top { get; private set; }

    public int Width { get; private set; }

    public int Height { get; private set; }

    /// <summary>False if the outline is too complex or larger than the largest bitmap.</summary>
    public bool Build(GlyphPath path, double scaleX, double scaleY)
    {
        _edgeCount = 0;
        _edgePixels = 0;
        _minX = _minY = double.MaxValue;
        _maxX = _maxY = double.MinValue;
        Left = Top = Width = Height = 0;

        ReadOnlySpan<double> c = path.Coordinates;
        int i = 0;
        bool isOpen = false;
        foreach (PathVerb verb in path.Verbs)
        {
            bool fits = true;
            switch (verb)
            {
                case PathVerb.Move:
                    fits = !isOpen || LineTo(_startX, _startY);
                    _x = _startX = c[i] * scaleX;
                    _y = _startY = c[i + 1] * -scaleY;
                    isOpen = true;
                    i += 2;
                    break;
                case PathVerb.Line:
                    fits = LineTo(c[i] * scaleX, c[i + 1] * -scaleY);
                    i += 2;
                    break;
                case PathVerb.Quadratic:
                    fits = QuadraticTo(c[i] * scaleX, c[i + 1] * -scaleY, c[i + 2] * scaleX, c[i + 3] * -scaleY);
                    i += 4;
                    break;
                case PathVerb.Cubic:
                    fits = CubicTo(c[i] * scaleX, c[i + 1] * -scaleY, c[i + 2] * scaleX, c[i + 3] * -scaleY,
                        c[i + 4] * scaleX, c[i + 5] * -scaleY);
                    i += 6;
                    break;
            }

            if (!fits)
            {
                return false;
            }
        }

        if (isOpen && !LineTo(_startX, _startY))
        {
            return false;
        }

        if (_edgeCount == 0)
        {
            return true;
        }

        double left = Math.Floor(_minX + Snap), right = Math.Ceiling(_maxX - Snap);
        double top = Math.Floor(_minY + Snap), bottom = Math.Ceiling(_maxY - Snap);
        if (right <= left || bottom <= top)
        {
            return true; // No area.
        }

        if (right - left > FontLimits.MaxBitmapSide || bottom - top > FontLimits.MaxBitmapSide
            || Math.Abs(left) > FontLimits.MaxCoordinate || Math.Abs(top) > FontLimits.MaxCoordinate)
        {
            return false;
        }

        Left = (int)left;
        Top = (int)top;
        Width = (int)(right - left);
        Height = (int)(bottom - top);
        return true;
    }

    /// <summary>Writes Width x Height coverage bytes, rows top first.</summary>
    public void Fill(Span<byte> alpha8)
    {
        int width = Width, height = Height;
        if (width == 0)
        {
            return;
        }

        // Two spare cells: an edge on the right side of the box writes there.
        int stride = width + 2;
        if (_cells.Length < stride * height)
        {
            _cells = new double[Math.Max(stride * height, 4096)];
        }

        Span<double> cells = _cells.AsSpan(0, stride * height);
        cells.Clear();
        ReadOnlySpan<double> edges = _edges.AsSpan(0, _edgeCount * 4);
        for (int e = 0; e < edges.Length; e += 4)
        {
            Accumulate(cells, stride, edges[e] - Left, edges[e + 1] - Top, edges[e + 2] - Left, edges[e + 3] - Top);
        }

        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<double> row = cells.Slice(y * stride, width);
            Span<byte> target = alpha8.Slice(y * width, width);
            double winding = 0;
            for (int x = 0; x < row.Length; x++)
            {
                winding += row[x];
                target[x] = (byte)((Math.Min(Math.Abs(winding), 1) * 255) + 0.5);
            }
        }
    }

    private void Accumulate(Span<double> cells, int stride, double x0, double y0, double x1, double y1)
    {
        double direction = 1;
        if (y0 > y1)
        {
            (x0, y0, x1, y1) = (x1, y1, x0, y0);
            direction = -1;
        }

        double top = Math.Max(y0, 0), bottom = Math.Min(y1, Height);
        if (!(bottom > top))
        {
            return;
        }

        double slope = (x1 - x0) / (y1 - y0);
        for (int row = (int)top; row < bottom; row++)
        {
            double from = Math.Max(top, row), to = Math.Min(bottom, row + 1);
            double a = Math.Clamp(x0 + ((from - y0) * slope), 0, Width);
            double b = Math.Clamp(x0 + ((to - y0) * slope), 0, Width);
            AccumulateRow(cells.Slice(row * stride, stride), Math.Min(a, b), Math.Max(a, b), (to - from) * direction);
        }
    }

    /// <summary>The part of an edge within one row, from <paramref name="left"/> to <paramref name="right"/>.</summary>
    private static void AccumulateRow(Span<double> row, double left, double right, double rise)
    {
        int first = (int)left;
        if (right <= first + 1)
        {
            Add(row, first, (left + right) / 2, rise);
            return;
        }

        double perPixel = rise / (right - left);
        for (int column = first; column < right; column++)
        {
            double from = Math.Max(left, column), to = Math.Min(right, column + 1);
            Add(row, column, (from + to) / 2, (to - from) * perPixel);
        }
    }

    /// <summary>A piece within one pixel covers the part of the pixel right of its middle, and all pixels further right.</summary>
    private static void Add(Span<double> row, int column, double middle, double rise)
    {
        double inside = middle - column;
        row[column] += rise * (1 - inside);
        row[column + 1] += rise * inside;
    }

    private bool LineTo(double x, double y)
    {
        if (x == _x && y == _y)
        {
            return true;
        }

        _edgePixels += Math.Abs(x - _x) + Math.Abs(y - _y);
        if (_edgeCount >= FontLimits.MaxEdges || !(_edgePixels <= FontLimits.MaxEdgePixels))
        {
            return false;
        }

        int at = _edgeCount * 4;
        if (at == _edges.Length)
        {
            Array.Resize(ref _edges, _edges.Length * 2);
        }

        _edges[at] = _x;
        _edges[at + 1] = _y;
        _edges[at + 2] = x;
        _edges[at + 3] = y;
        _edgeCount++;

        _minX = Math.Min(_minX, Math.Min(_x, x));
        _maxX = Math.Max(_maxX, Math.Max(_x, x));
        _minY = Math.Min(_minY, Math.Min(_y, y));
        _maxY = Math.Max(_maxY, Math.Max(_y, y));
        _x = x;
        _y = y;
        return true;
    }

    private bool QuadraticTo(double x1, double y1, double x2, double y2)
    {
        double x0 = _x, y0 = _y;
        double bend = Length(x0 - (2 * x1) + x2, y0 - (2 * y1) + y2);
        int segments = Segments(bend / 4);
        for (int i = 1; i < segments; i++)
        {
            double t = (double)i / segments, u = 1 - t;
            if (!LineTo((u * u * x0) + (2 * u * t * x1) + (t * t * x2), (u * u * y0) + (2 * u * t * y1) + (t * t * y2)))
            {
                return false;
            }
        }

        return LineTo(x2, y2);
    }

    private bool CubicTo(double x1, double y1, double x2, double y2, double x3, double y3)
    {
        double x0 = _x, y0 = _y;
        double bend = Math.Max(Length(x0 - (2 * x1) + x2, y0 - (2 * y1) + y2), Length(x1 - (2 * x2) + x3, y1 - (2 * y2) + y3));
        int segments = Segments(bend * 0.75);
        for (int i = 1; i < segments; i++)
        {
            double t = (double)i / segments, u = 1 - t;
            double a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, d = t * t * t;
            if (!LineTo((a * x0) + (b * x1) + (c * x2) + (d * x3), (a * y0) + (b * y1) + (c * y2) + (d * y3)))
            {
                return false;
            }
        }

        return LineTo(x3, y3);
    }

    private static double Length(double x, double y) => Math.Sqrt((x * x) + (y * y));

    /// <summary>The error of n equal steps is <paramref name="error"/> / (n * n).</summary>
    private static int Segments(double error) => (int)Math.Clamp(Math.Ceiling(Math.Sqrt(error / Tolerance)), 1, MaxSegmentsPerCurve);
}
