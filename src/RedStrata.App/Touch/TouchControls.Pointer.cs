using System;
using RedStrata.Platform;

namespace RedStrata.App.Touch;

/// <summary>The fingers on the world of a game with a free cursor: one is a pointer and drags, two drag, pinch and turn.</summary>
public sealed partial class TouchControls
{
    /// <summary>Two fingers closer than this, in dp, count as this far apart: their distance and angle say little.</summary>
    private const double SmallestSpan = 40;

    /// <summary>Two fingers turn the world only after this angle, about 9 degrees, because nobody pinches in a straight line.</summary>
    private const double TurnSlop = 0.16;

    /// <summary>The two fingers of the previous frame are still down.</summary>
    private bool _pair;

    /// <summary>They moved far enough to mean it.</summary>
    private bool _pairMoved;
    private bool _pairTurns;
    private double _pairAngle;

    /// <summary>The fingers on the world. <see cref="PointerOver.None"/> without one.</summary>
    internal PointerState Pointer { get; private set; }

    /// <summary>In pixels.</summary>
    internal double PanX { get; private set; }

    internal double PanY { get; private set; }

    /// <summary>In doublings.</summary>
    internal double Pinch { get; private set; }

    /// <summary>In radians, clockwise on the screen.</summary>
    internal double Turn { get; private set; }

    /// <summary>
    /// The layout of a game with a free cursor (<see cref="InputMap.CaptureMouse"/> false) and no body to walk with: no stick and no jump
    /// button, only the menu button. A finger on the world is the <see cref="InputMap.Pointer"/>, and a tap or a hold presses no button until
    /// <see cref="SetLook"/> names one. A finger that holds a button does not drag the world, so it can draw. Buttons may be added afterwards.
    /// </summary>
    public void UsePointerLayout()
    {
        SetStick(Key.None, Key.None, Key.None, Key.None);
        SetLook(null, null);
        Clear();
        Add(MenuButton);
    }

    /// <summary>Drops the fingers on the world. They do nothing until they are lifted.</summary>
    internal void ReleaseWorld()
    {
        for (int i = 0; i < MaxFingers; i++)
        {
            if (_fingers[i].Used && _fingers[i].Role == Role.World)
            {
                _fingers[i] = default;
            }
        }

        _pair = false;
        ClearPointer();
    }

    private void ClearPointer()
    {
        Pointer = default;
        PanX = 0;
        PanY = 0;
        Pinch = 0;
        Turn = 0;
    }

    /// <summary>How many fingers are down on the world.</summary>
    private int CountWorld()
    {
        int count = 0;
        for (int i = 0; i < MaxFingers; i++)
        {
            count += _fingers[i].Used && _fingers[i].Role == Role.World && !Lifted(_fingers[i]) ? 1 : 0;
        }

        return count;
    }

    /// <summary>Turns the fingers on the world into the pointer and its motion, and lets go of the lifted ones.</summary>
    private void ReadWorld(float density, double now)
    {
        ClearPointer();
        bool lifting = false;
        for (int i = 0; i < MaxFingers; i++)
        {
            lifting |= _fingers[i].Used && _fingers[i].Role == Role.World && !_fingers[i].Fresh && Lifted(_fingers[i]);
        }

        // A finger that came down in the frame in which another one was lifted was never down together with it. It waits for the next frame.
        int first = -1, second = -1;
        for (int i = 0; i < MaxFingers; i++)
        {
            if (_fingers[i].Used && _fingers[i].Role == Role.World && !(lifting && _fingers[i].Fresh))
            {
                (first, second) = first < 0 ? (i, second) : second < 0 ? (first, i) : (first, second);
            }
        }

        if (second >= 0)
        {
            ReadTwo(ref _fingers[first], ref _fingers[second], density);
        }
        else if (first >= 0)
        {
            ReadOne(ref _fingers[first], density, now);
        }

        _pair = second >= 0 && !Lifted(_fingers[first]) && !Lifted(_fingers[second]);
        Finish(first);
        Finish(second);
    }

    private static bool Lifted(in Finger finger) => finger.Phase is TouchPhase.Ended or TouchPhase.Cancelled;

    private void Finish(int index)
    {
        if (index < 0)
        {
            return;
        }

        _fingers[index].Fresh = false;
        if (Lifted(_fingers[index]))
        {
            _fingers[index] = default;
        }
    }

    private void ReadOne(ref Finger finger, float density, double now)
    {
        if (finger.Phase == TouchPhase.Cancelled)
        {
            return;
        }

        bool ended = finger.Phase == TouchPhase.Ended, clicked = false;
        double dx = finger.DX, dy = finger.DY;
        if (!finger.Moved && !finger.Holding)
        {
            finger.Moved = InputMap.LeavesSlop(finger.X - finger.StartX, finger.Y - finger.StartY, Slop * density, out dx, out dy);
            bool mayClick = !finger.Moved && !finger.Spent;
            if (mayClick && ended)
            {
                clicked = true;
                Pressed |= _tap;
            }
            else if (mayClick && _hold != 0 && now - finger.StartTime >= _holdSeconds)
            {
                finger.Holding = true;
                Pressed |= _hold;
            }
        }

        if (finger.Moved && _map.LeftPans)
        {
            PanX = dx;
            PanY = dy;
        }

        // A click is where the finger came down: it rolls when it is lifted.
        Pointer = new PointerState(clicked ? finger.StartX : finger.X, clicked ? finger.StartY : finger.Y, PointerOver.World,
            !ended, finger.Fresh, clicked)
        {
            Dragged = finger.Moved && !finger.Spent,
            StartX = finger.StartX,
            StartY = finger.StartY,
        };
    }

    private void ReadTwo(ref Finger a, ref Finger b, float density)
    {
        if (!_pair || a.Fresh || b.Fresh)
        {
            // A drag of the first finger goes on without a new start.
            _pairMoved = a.Moved || b.Moved;
            _pairTurns = false;
            _pairAngle = 0;
            a.Spent = b.Spent = true;
            a.Holding = b.Holding = false;
            (a.StartX, a.StartY) = (a.X - a.DX, a.Y - a.DY);
            (b.StartX, b.StartY) = (b.X - b.DX, b.Y - b.DY);
        }

        if (a.Phase == TouchPhase.Cancelled || b.Phase == TouchPhase.Cancelled)
        {
            Finger other = a.Phase == TouchPhase.Cancelled ? b : a;
            Pointer = other.Phase == TouchPhase.Cancelled ? default
                : new PointerState(other.X, other.Y, PointerOver.World, !Lifted(other), false, false);
            return;
        }

        Pointer = new PointerState((a.X + (double)b.X) / 2, (a.Y + (double)b.Y) / 2, PointerOver.World, !(Lifted(a) && Lifted(b)), false, false);
        double slop = Slop * density;
        _pairMoved = _pairMoved || InputMap.LeavesSlop(a.X - a.StartX, a.Y - a.StartY, slop, out _, out _)
            || InputMap.LeavesSlop(b.X - b.StartX, b.Y - b.StartY, slop, out _, out _);
        if (!_pairMoved)
        {
            return;
        }

        a.Moved = b.Moved = true;
        PanX = (a.DX + (double)b.DX) / 2;
        PanY = (a.DY + (double)b.DY) / 2;
        double x = b.X - a.X, y = b.Y - a.Y, oldX = x - (b.DX - a.DX), oldY = y - (b.DY - a.DY), least = SmallestSpan * density;
        double span = Math.Sqrt((x * x) + (y * y)), oldSpan = Math.Sqrt((oldX * oldX) + (oldY * oldY));
        Pinch = Math.Log2(Math.Max(span, least) / Math.Max(oldSpan, least));
        if (span < least || oldSpan < least)
        {
            return;
        }

        double angle = Math.Atan2((oldX * y) - (oldY * x), (oldX * x) + (oldY * y));
        if (_pairTurns)
        {
            Turn = angle;
        }
        else
        {
            _pairAngle += angle;
            _pairTurns = Math.Abs(_pairAngle) > TurnSlop;
        }
    }
}
