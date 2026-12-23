using System;

namespace RedStrata.Fonts;

/// <summary>Outlines from the 'glyf' and 'loca' tables: quadratic curves, simple and composite glyphs.</summary>
internal sealed class TrueTypeOutlines
{
    private const int OnCurve = 1;
    private const int ShortX = 2;
    private const int ShortY = 4;
    private const int Repeat = 8;
    private const int SameOrPositiveX = 16;
    private const int SameOrPositiveY = 32;

    private const int ArgumentsAreWords = 1;
    private const int ArgumentsAreOffsets = 2;
    private const int HasScale = 8;
    private const int MoreComponents = 0x20;
    private const int HasXyScale = 0x40;
    private const int HasMatrix = 0x80;
    private const int UseMyMetrics = 0x200;
    private const int ScaledOffset = 0x800;
    private const int UnscaledOffset = 0x1000;

    private readonly ReadOnlyMemory<byte> _glyf;
    private readonly ReadOnlyMemory<byte> _loca;
    private readonly bool _longOffsets;
    private readonly int _glyphCount;

    public TrueTypeOutlines(ReadOnlyMemory<byte> glyf, ReadOnlyMemory<byte> loca, bool longOffsets, int glyphCount)
    {
        if ((glyphCount + 1L) * (longOffsets ? 4 : 2) > loca.Length)
        {
            throw new FontFormatException("The 'loca' table is too short for the number of glyphs.");
        }

        _glyf = glyf;
        _loca = loca;
        _longOffsets = longOffsets;
        _glyphCount = glyphCount;
    }

    /// <summary>Puts the outline of a glyph into <see cref="GlyphScratch.Path"/>.</summary>
    /// <param name="glyph">Index in the font.</param>
    /// <param name="scratch">Receives the points and the path.</param>
    /// <param name="metricsGlyph">The glyph that <see cref="MetricsGlyph"/> names for this one.</param>
    /// <param name="leftBearing">
    /// Where 'hmtx' puts the left edge of <paramref name="metricsGlyph"/>. The outline is moved there, as the system rasterizers do; the edge
    /// stored with the points differs in some fonts.
    /// </param>
    public void Read(int glyph, int metricsGlyph, int? leftBearing, GlyphScratch scratch)
    {
        scratch.PointCount = 0;
        int components = 0;
        ReadGlyph(glyph, scratch, Affine.Identity, 0, ref components);
        ReadOnlySpan<byte> data = Data(glyph);
        ReadOnlySpan<byte> metrics = Data(metricsGlyph);
        if (leftBearing is { } bearing && !metrics.IsEmpty)
        {
            int shift = bearing - BigEndian.S16(metrics, 2);
            if (shift != 0)
            {
                scratch.MovePoints(shift);
            }
        }

        Trace(scratch.Points, scratch.Path);
    }

    /// <summary>
    /// The glyph whose metrics place this one: a part of a composite glyph marked "use my metrics", else the glyph itself.
    /// </summary>
    public int MetricsGlyph(int glyph)
    {
        for (int depth = 0; depth < FontLimits.MaxCompositeDepth; depth++)
        {
            ReadOnlySpan<byte> data = Data(glyph);
            if (data.IsEmpty || BigEndian.S16(data, 0) >= 0)
            {
                break;
            }

            int marked = -1;
            int position = 10;
            int flags, components = 0;
            do
            {
                if (++components > FontLimits.MaxComponents)
                {
                    throw new FontFormatException("A composite glyph has too many components.");
                }

                flags = BigEndian.U16(data, position);
                if ((flags & UseMyMetrics) != 0)
                {
                    marked = BigEndian.U16(data, position + 2);
                }

                position += 4 + ((flags & ArgumentsAreWords) != 0 ? 4 : 2) + TransformBytes(flags);
            }
            while ((flags & MoreComponents) != 0);

            if (marked < 0)
            {
                break;
            }

            glyph = marked;
        }

        return glyph;
    }

    private static int TransformBytes(int flags) =>
        (flags & HasScale) != 0 ? 2 : (flags & HasXyScale) != 0 ? 4 : (flags & HasMatrix) != 0 ? 8 : 0;

    /// <summary>The 'glyf' entry of a glyph; empty for a glyph without outline.</summary>
    private ReadOnlySpan<byte> Data(int glyph)
    {
        if ((uint)glyph >= (uint)_glyphCount)
        {
            throw new FontFormatException("A glyph index is out of range.");
        }

        ReadOnlySpan<byte> loca = _loca.Span;
        long start, end;
        if (_longOffsets)
        {
            start = BigEndian.U32(loca, glyph * 4);
            end = BigEndian.U32(loca, (glyph * 4) + 4);
        }
        else
        {
            start = BigEndian.U16(loca, glyph * 2) * 2;
            end = BigEndian.U16(loca, (glyph * 2) + 2) * 2;
        }

        if (start == end)
        {
            return default;
        }

        if (start > end || end > _glyf.Length)
        {
            throw BigEndian.Truncated();
        }

        return _glyf.Span[(int)start..(int)end];
    }

    private void ReadGlyph(int glyph, GlyphScratch scratch, in Affine transform, int depth, ref int components)
    {
        ReadOnlySpan<byte> data = Data(glyph);
        if (data.IsEmpty)
        {
            return;
        }

        int contours = BigEndian.S16(data, 0);
        if (contours >= 0)
        {
            ReadSimple(data, contours, scratch, transform);
        }
        else
        {
            ReadComposite(data, scratch, transform, depth, ref components);
        }
    }

    private static void ReadSimple(ReadOnlySpan<byte> data, int contours, GlyphScratch scratch, in Affine transform)
    {
        if (contours > FontLimits.MaxContours)
        {
            throw new FontFormatException("A glyph has too many contours.");
        }

        if (contours == 0)
        {
            return;
        }

        int ends = 10;
        int last = -1;
        for (int i = 0; i < contours; i++)
        {
            int end = BigEndian.U16(data, ends + (i * 2));
            if (end < last)
            {
                throw new FontFormatException("The contours of a glyph are out of order.");
            }

            last = end;
        }

        int count = last + 1;
        if (count > FontLimits.MaxPoints - scratch.PointCount)
        {
            throw new FontFormatException("A glyph has too many points.");
        }

        int instructions = ends + (contours * 2);
        int position = instructions + 2 + BigEndian.U16(data, instructions);

        // Flags come first, then all x, then all y. The first pass over the flags finds where x and y start.
        int flagsStart = position;
        int xBytes = 0;
        for (int i = 0; i < count;)
        {
            int flag = BigEndian.U8(data, position++);
            int run = (flag & Repeat) != 0 ? 1 + BigEndian.U8(data, position++) : 1;
            run = Math.Min(run, count - i);
            xBytes += run * ((flag & ShortX) != 0 ? 1 : (flag & SameOrPositiveX) != 0 ? 0 : 2);
            i += run;
        }

        int xPosition = position;
        int yPosition = position + xBytes;
        position = flagsStart;
        int x = 0, y = 0, contour = 0, repeats = 0, current = 0;
        int contourEnd = BigEndian.U16(data, ends);
        for (int i = 0; i < count; i++)
        {
            if (repeats > 0)
            {
                repeats--;
            }
            else
            {
                current = BigEndian.U8(data, position++);
                if ((current & Repeat) != 0)
                {
                    repeats = BigEndian.U8(data, position++);
                }
            }

            x += Delta(data, ref xPosition, current, ShortX, SameOrPositiveX);
            y += Delta(data, ref yPosition, current, ShortY, SameOrPositiveY);
            bool endsContour = i == contourEnd;
            scratch.AddPoint(new TrueTypePoint(transform.X(x, y), transform.Y(x, y), (current & OnCurve) != 0, endsContour));
            if (endsContour)
            {
                // A contour that ends at the same point as the one before it is empty.
                while (++contour < contours && (contourEnd = BigEndian.U16(data, ends + (contour * 2))) == i)
                {
                }
            }
        }
    }

    private static int Delta(ReadOnlySpan<byte> data, ref int position, int flags, int isShort, int sameOrPositive)
    {
        if ((flags & isShort) != 0)
        {
            int value = BigEndian.U8(data, position++);
            return (flags & sameOrPositive) != 0 ? value : -value;
        }

        if ((flags & sameOrPositive) != 0)
        {
            return 0;
        }

        int delta = BigEndian.S16(data, position);
        position += 2;
        return delta;
    }

    private void ReadComposite(ReadOnlySpan<byte> data, GlyphScratch scratch, in Affine transform, int depth, ref int components)
    {
        if (depth >= FontLimits.MaxCompositeDepth)
        {
            throw new FontFormatException("Composite glyphs are nested too deeply.");
        }

        int first = scratch.PointCount;
        int position = 10;
        int flags;
        do
        {
            if (++components > FontLimits.MaxComponents)
            {
                throw new FontFormatException("A composite glyph has too many components.");
            }

            flags = BigEndian.U16(data, position);
            int glyph = BigEndian.U16(data, position + 2);
            position += 4;

            bool offsets = (flags & ArgumentsAreOffsets) != 0;
            int argument1, argument2;
            if ((flags & ArgumentsAreWords) != 0)
            {
                argument1 = offsets ? BigEndian.S16(data, position) : BigEndian.U16(data, position);
                argument2 = offsets ? BigEndian.S16(data, position + 2) : BigEndian.U16(data, position + 2);
                position += 4;
            }
            else
            {
                argument1 = offsets ? (sbyte)BigEndian.U8(data, position) : BigEndian.U8(data, position);
                argument2 = offsets ? (sbyte)BigEndian.U8(data, position + 1) : BigEndian.U8(data, position + 1);
                position += 2;
            }

            double a = 1, b = 0, c = 0, d = 1;
            if ((flags & HasScale) != 0)
            {
                a = d = F2Dot14(data, ref position);
            }
            else if ((flags & HasXyScale) != 0)
            {
                a = F2Dot14(data, ref position);
                d = F2Dot14(data, ref position);
            }
            else if ((flags & HasMatrix) != 0)
            {
                a = F2Dot14(data, ref position);
                b = F2Dot14(data, ref position);
                c = F2Dot14(data, ref position);
                d = F2Dot14(data, ref position);
            }

            var local = new Affine(a, b, c, d, 0, 0);
            if (offsets)
            {
                bool scaled = (flags & (ScaledOffset | UnscaledOffset)) == ScaledOffset;
                local = local with
                {
                    E = scaled ? local.X(argument1, argument2) : argument1,
                    F = scaled ? local.Y(argument1, argument2) : argument2,
                };
                ReadGlyph(glyph, scratch, transform.After(local), depth + 1, ref components);
            }
            else
            {
                // Point matching: the component moves so that its point lands on a point that is already there.
                int childStart = scratch.PointCount;
                ReadGlyph(glyph, scratch, transform.After(local), depth + 1, ref components);
                Span<TrueTypePoint> points = scratch.Points;
                if (argument1 >= childStart - first || argument2 >= points.Length - childStart)
                {
                    throw new FontFormatException("A composite glyph matches a point that does not exist.");
                }

                double dx = points[first + argument1].X - points[childStart + argument2].X;
                double dy = points[first + argument1].Y - points[childStart + argument2].Y;
                for (int i = childStart; i < points.Length; i++)
                {
                    points[i].X += dx;
                    points[i].Y += dy;
                }
            }
        }
        while ((flags & MoreComponents) != 0);
    }

    private static double F2Dot14(ReadOnlySpan<byte> data, ref int position)
    {
        double value = BigEndian.S16(data, position) / 16384.0;
        position += 2;
        return value;
    }

    /// <summary>Turns points into curves. Between two points off the curve lies an implied point on it.</summary>
    private static void Trace(ReadOnlySpan<TrueTypePoint> points, GlyphPath path)
    {
        int start = 0;
        for (int i = 0; i < points.Length; i++)
        {
            if (points[i].EndsContour)
            {
                TraceContour(points[start..(i + 1)], path);
                start = i + 1;
            }
        }
    }

    private static void TraceContour(ReadOnlySpan<TrueTypePoint> contour, GlyphPath path)
    {
        int count = contour.Length;
        if (count < 2)
        {
            return;
        }

        int first = 0;
        while (first < count && !contour[first].OnCurve)
        {
            first++;
        }

        double startX, startY;
        int next, remaining;
        if (first < count)
        {
            startX = contour[first].X;
            startY = contour[first].Y;
            next = first + 1;
            remaining = count - 1;
        }
        else
        {
            startX = (contour[0].X + contour[count - 1].X) / 2;
            startY = (contour[0].Y + contour[count - 1].Y) / 2;
            next = 0;
            remaining = count;
        }

        path.Move(startX, startY);
        bool hasControl = false;
        double controlX = 0, controlY = 0;
        for (int i = 0; i < remaining; i++)
        {
            TrueTypePoint point = contour[(next + i) % count];
            if (point.OnCurve)
            {
                if (hasControl)
                {
                    path.Quadratic(controlX, controlY, point.X, point.Y);
                    hasControl = false;
                }
                else
                {
                    path.Line(point.X, point.Y);
                }
            }
            else
            {
                if (hasControl)
                {
                    path.Quadratic(controlX, controlY, (controlX + point.X) / 2, (controlY + point.Y) / 2);
                }

                controlX = point.X;
                controlY = point.Y;
                hasControl = true;
            }
        }

        if (hasControl)
        {
            path.Quadratic(controlX, controlY, startX, startY);
        }
    }
}
