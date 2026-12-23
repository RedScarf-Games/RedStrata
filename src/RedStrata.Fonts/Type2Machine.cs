using System;

namespace RedStrata.Fonts;

/// <summary>Runs the Type 2 charstring of one glyph into a path. Hints are counted and skipped.</summary>
internal ref struct Type2Machine
{
    private readonly CffOutlines _font;
    private readonly ReadOnlySpan<byte> _data;
    private readonly GlyphPath _path;
    private readonly Span<double> _stack;
    private readonly Span<double> _transient;

    private CffIndex _localSubroutines;
    private Affine _transform;
    private int _count;
    private int _stems;
    private int _operations;
    private double _x;
    private double _y;

    /// <summary>Offset of the accent of an accented glyph.</summary>
    private double _originX;
    private double _originY;
    private bool _isOpen;
    private bool _ended;
    private bool _isPart;

    public Type2Machine(CffOutlines font, ReadOnlySpan<byte> data, GlyphScratch scratch)
    {
        _font = font;
        _data = data;
        _path = scratch.Path;
        _stack = scratch.Stack;
        _transient = scratch.Transient;
    }

    public void Draw(int glyph)
    {
        _transient.Clear();
        (int start, int length) = _font.CharString(_data, glyph, out _localSubroutines, out _transform);
        _count = 0;
        _stems = 0;
        _x = 0;
        _y = 0;
        _isOpen = false;
        _ended = false;
        Run(_data.Slice(start, length), 0);
    }

    private void Run(ReadOnlySpan<byte> code, int depth)
    {
        int position = 0;
        while (position < code.Length && !_ended)
        {
            if (++_operations > FontLimits.MaxCharStringOperations)
            {
                throw new FontFormatException("A charstring runs too long.");
            }

            int b = code[position++];
            if (b == 28)
            {
                Push(BigEndian.S16(code, position));
                position += 2;
            }
            else if (b >= 32)
            {
                if (b <= 246)
                {
                    Push(b - 139);
                }
                else if (b <= 250)
                {
                    Push(((b - 247) * 256) + BigEndian.U8(code, position++) + 108);
                }
                else if (b <= 254)
                {
                    Push((-(b - 251) * 256) - BigEndian.U8(code, position++) - 108);
                }
                else
                {
                    Push((int)BigEndian.U32(code, position) / 65536.0);
                    position += 4;
                }
            }
            else
            {
                switch (b)
                {
                    case 1 or 3 or 18 or 23: // hstem, vstem, hstemhm, vstemhm
                        _stems += _count / 2;
                        _count = 0;
                        break;
                    case 19 or 20: // hintmask, cntrmask
                        _stems += _count / 2;
                        _count = 0;
                        position += (_stems + 7) / 8;
                        break;
                    case 10:
                        Call(_localSubroutines, depth);
                        break;
                    case 29:
                        Call(_font.GlobalSubroutines, depth);
                        break;
                    case 11: // return
                        return;
                    case 14:
                        End(depth);
                        break;
                    case 12:
                        Escaped(BigEndian.U8(code, position++));
                        break;
                    default:
                        Draw(b, _stack[.._count]);
                        _count = 0;
                        break;
                }
            }
        }
    }

    /// <summary>The path operators. Arguments of a move are taken from the top, which skips a leading glyph width.</summary>
    private void Draw(int operation, ReadOnlySpan<double> a)
    {
        int n = a.Length;
        switch (operation)
        {
            case 21: // rmoveto
                Require(n, 2);
                Move(a[n - 2], a[n - 1]);
                break;
            case 22: // hmoveto
                Require(n, 1);
                Move(a[n - 1], 0);
                break;
            case 4: // vmoveto
                Require(n, 1);
                Move(0, a[n - 1]);
                break;
            case 5: // rlineto
                for (int i = 0; i + 2 <= n; i += 2)
                {
                    Line(a[i], a[i + 1]);
                }

                break;
            case 6 or 7: // hlineto, vlineto: the two directions alternate
                for (int i = 0; i < n; i++)
                {
                    bool horizontal = (operation == 6) == ((i & 1) == 0);
                    Line(horizontal ? a[i] : 0, horizontal ? 0 : a[i]);
                }

                break;
            case 8: // rrcurveto
                for (int i = 0; i + 6 <= n; i += 6)
                {
                    Curve(a[i], a[i + 1], a[i + 2], a[i + 3], a[i + 4], a[i + 5]);
                }

                break;
            case 24: // rcurveline
            {
                int i = 0;
                for (; i + 8 <= n; i += 6)
                {
                    Curve(a[i], a[i + 1], a[i + 2], a[i + 3], a[i + 4], a[i + 5]);
                }

                Require(n - i, 2);
                Line(a[i], a[i + 1]);
                break;
            }

            case 25: // rlinecurve
            {
                int i = 0;
                for (; i + 8 <= n; i += 2)
                {
                    Line(a[i], a[i + 1]);
                }

                Require(n - i, 6);
                Curve(a[i], a[i + 1], a[i + 2], a[i + 3], a[i + 4], a[i + 5]);
                break;
            }

            case 26: // vvcurveto
            {
                int i = n & 1;
                double dx = i == 1 ? a[0] : 0;
                for (; i + 4 <= n; i += 4)
                {
                    Curve(dx, a[i], a[i + 1], a[i + 2], 0, a[i + 3]);
                    dx = 0;
                }

                break;
            }

            case 27: // hhcurveto
            {
                int i = n & 1;
                double dy = i == 1 ? a[0] : 0;
                for (; i + 4 <= n; i += 4)
                {
                    Curve(a[i], dy, a[i + 1], a[i + 2], a[i + 3], 0);
                    dy = 0;
                }

                break;
            }

            case 30 or 31: // vhcurveto, hvcurveto: the start tangent alternates
            {
                bool horizontal = operation == 31;
                for (int i = 0; i + 4 <= n; i += 4)
                {
                    double last = n - i == 5 ? a[i + 4] : 0;
                    if (horizontal)
                    {
                        Curve(a[i], 0, a[i + 1], a[i + 2], last, a[i + 3]);
                    }
                    else
                    {
                        Curve(0, a[i], a[i + 1], a[i + 2], a[i + 3], last);
                    }

                    horizontal = !horizontal;
                }

                break;
            }

            default:
                throw new FontFormatException("A charstring has a reserved operator.");
        }
    }

    private void Escaped(int operation)
    {
        ReadOnlySpan<double> a = _stack[.._count];
        switch (operation)
        {
            case 34: // hflex
                Require(_count, 7);
                Curve(a[0], 0, a[1], a[2], a[3], 0);
                Curve(a[4], 0, a[5], -a[2], a[6], 0);
                _count = 0;
                break;
            case 35: // flex
                Require(_count, 12);
                Curve(a[0], a[1], a[2], a[3], a[4], a[5]);
                Curve(a[6], a[7], a[8], a[9], a[10], a[11]);
                _count = 0;
                break;
            case 36: // hflex1
                Require(_count, 9);
                Curve(a[0], a[1], a[2], a[3], a[4], 0);
                Curve(a[5], 0, a[6], a[7], a[8], -(a[1] + a[3] + a[7]));
                _count = 0;
                break;
            case 37: // flex1
            {
                Require(_count, 11);
                double dx = a[0] + a[2] + a[4] + a[6] + a[8];
                double dy = a[1] + a[3] + a[5] + a[7] + a[9];
                bool horizontal = Math.Abs(dx) > Math.Abs(dy);
                Curve(a[0], a[1], a[2], a[3], a[4], a[5]);
                Curve(a[6], a[7], a[8], a[9], horizontal ? a[10] : -dx, horizontal ? -dy : a[10]);
                _count = 0;
                break;
            }

            case 0: // dotsection, obsolete
                _count = 0;
                break;
            default:
                Calculate(operation);
                break;
        }
    }

    /// <summary>The arithmetic and storage operators, which work on the stack and keep the rest of it.</summary>
    private void Calculate(int operation)
    {
        switch (operation)
        {
            case 3:
            {
                double b = Pop(), a = Pop();
                Push(a != 0 && b != 0 ? 1 : 0);
                break;
            }

            case 4:
            {
                double b = Pop(), a = Pop();
                Push(a != 0 || b != 0 ? 1 : 0);
                break;
            }

            case 5:
                Push(Pop() == 0 ? 1 : 0);
                break;
            case 9:
                Push(Math.Abs(Pop()));
                break;
            case 10:
                Push(Pop() + Pop());
                break;
            case 11:
            {
                double b = Pop(), a = Pop();
                Push(a - b);
                break;
            }

            case 12:
            {
                double b = Pop(), a = Pop();
                Push(a / b);
                break;
            }

            case 14:
                Push(-Pop());
                break;
            case 15:
                Push(Pop() == Pop() ? 1 : 0);
                break;
            case 18:
                Pop();
                break;
            case 20:
            {
                int index = Index(Pop(), _transient.Length);
                _transient[index] = Pop();
                break;
            }

            case 21:
                Push(_transient[Index(Pop(), _transient.Length)]);
                break;
            case 22:
            {
                double v2 = Pop(), v1 = Pop(), s2 = Pop(), s1 = Pop();
                Push(v1 <= v2 ? s1 : s2);
                break;
            }

            case 23: // random: fixed, so that a glyph looks the same every time
                Push(0.5);
                break;
            case 24:
                Push(Pop() * Pop());
                break;
            case 26:
                Push(Math.Sqrt(Math.Max(0, Pop())));
                break;
            case 27:
            {
                double a = Pop();
                Push(a);
                Push(a);
                break;
            }

            case 28:
            {
                double b = Pop(), a = Pop();
                Push(b);
                Push(a);
                break;
            }

            case 29:
            {
                double requested = Pop();
                int index = requested > 0 ? Index(requested, _count) : 0;
                Require(_count, index + 1);
                Push(_stack[_count - 1 - index]);
                break;
            }

            case 30:
            {
                double shiftValue = Pop();
                int size = Index(Pop(), _count + 1);
                if (size > 0 && Math.Abs(shiftValue) <= FontLimits.MaxCoordinate)
                {
                    Span<double> part = _stack.Slice(_count - size, size);
                    int shift = Wrap((int)shiftValue % size, size);
                    part.Reverse();
                    part[..shift].Reverse();
                    part[shift..].Reverse();
                }

                break;
            }

            default:
                throw new FontFormatException("A charstring has a reserved operator.");
        }
    }

    private static int Wrap(int remainder, int size) => remainder < 0 ? remainder + size : remainder;

    private static int Index(double value, int length) =>
        value >= 0 && value < length ? (int)value : throw new FontFormatException("A charstring index is out of range.");

    private static void Require(int have, int need)
    {
        if (have < need)
        {
            throw new FontFormatException("A charstring operator lacks arguments.");
        }
    }

    private void Push(double value)
    {
        if (_count == _stack.Length)
        {
            throw new FontFormatException("A charstring overflows the argument stack.");
        }

        _stack[_count++] = value;
    }

    private double Pop()
    {
        Require(_count, 1);
        return _stack[--_count];
    }

    private void Call(in CffIndex subroutines, int depth)
    {
        if (depth >= FontLimits.MaxSubroutineDepth)
        {
            throw new FontFormatException("Charstring subroutines are nested too deeply.");
        }

        int bias = subroutines.Count < 1240 ? 107 : subroutines.Count < 33900 ? 1131 : 32768;
        double number = Pop() + bias;
        (int start, int length) = subroutines.Entry(_data, Index(number, subroutines.Count));
        Run(_data.Slice(start, length), depth + 1);
    }

    /// <summary>'endchar'. With four arguments it places two glyphs of the standard encoding: a letter and its accent.</summary>
    private void End(int depth)
    {
        _ended = true;
        if (_count < 4)
        {
            return;
        }

        if (_isPart)
        {
            throw new FontFormatException("Accented glyphs are nested.");
        }

        double accentX = _stack[_count - 4], accentY = _stack[_count - 3];
        int letter = _font.GlyphOfStandardCode(_data, Index(_stack[_count - 2], 256));
        int accent = _font.GlyphOfStandardCode(_data, Index(_stack[_count - 1], 256));
        _isPart = true;
        Draw(letter);
        _originX = accentX;
        _originY = accentY;
        Draw(accent);
        _ended = true;
    }

    private void Move(double dx, double dy)
    {
        _x += dx;
        _y += dy;
        _isOpen = false;
    }

    /// <summary>A contour enters the path only when something is drawn in it.</summary>
    private void Open()
    {
        if (!_isOpen)
        {
            double x = _x + _originX, y = _y + _originY;
            _path.Move(_transform.X(x, y), _transform.Y(x, y));
            _isOpen = true;
        }
    }

    private void Line(double dx, double dy)
    {
        Open();
        _x += dx;
        _y += dy;
        double x = _x + _originX, y = _y + _originY;
        _path.Line(_transform.X(x, y), _transform.Y(x, y));
    }

    private void Curve(double dx1, double dy1, double dx2, double dy2, double dx3, double dy3)
    {
        Open();
        double x1 = _x + _originX + dx1, y1 = _y + _originY + dy1;
        double x2 = x1 + dx2, y2 = y1 + dy2;
        double x3 = x2 + dx3, y3 = y2 + dy3;
        _x += dx1 + dx2 + dx3;
        _y += dy1 + dy2 + dy3;
        _path.Cubic(_transform.X(x1, y1), _transform.Y(x1, y1), _transform.X(x2, y2), _transform.Y(x2, y2),
            _transform.X(x3, y3), _transform.Y(x3, y3));
    }
}
