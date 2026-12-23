using System;

namespace RedStrata.Platform.Mobile;

/// <summary>The touches of one frame. A touch is in one phase per frame, so a short tap takes two frames.</summary>
internal sealed class TouchFrame
{
    public const int Capacity = 10;

    private readonly TouchPoint[] _touches = new TouchPoint[Capacity];
    private int _count;

    public ReadOnlySpan<TouchPoint> Touches => _touches.AsSpan(0, _count);

    /// <summary>Removes the touches that ended and turns the others into held ones.</summary>
    public void Advance()
    {
        int kept = 0;
        for (int i = 0; i < _count; i++)
        {
            TouchPoint touch = _touches[i];
            if (touch.Phase is TouchPhase.Began or TouchPhase.Held)
            {
                _touches[kept++] = touch with { Phase = TouchPhase.Held };
            }
        }

        _count = kept;
    }

    /// <summary>Returns false if the event has to wait for the next frame.</summary>
    public bool TryApply(in TouchEvent e, double now)
    {
        int index = IndexOf(e.Id);
        if (e.Phase == TouchPhase.Began)
        {
            if (index >= 0 || _count == Capacity)
            {
                return false;
            }

            _touches[_count++] = new TouchPoint(e.Id, TouchPhase.Began, e.X, e.Y, e.X, e.Y, now, false);
            return true;
        }

        if (index < 0)
        {
            return true;
        }

        TouchPoint touch = _touches[index];
        if (e.Phase == TouchPhase.Held)
        {
            _touches[index] = touch with { X = e.X, Y = e.Y };
            return true;
        }

        if (touch.Phase == TouchPhase.Began)
        {
            return false;
        }

        _touches[index] = touch with { Phase = e.Phase, X = e.X, Y = e.Y };
        return true;
    }

    public void Claim(int id)
    {
        int index = IndexOf(id);
        if (index >= 0)
        {
            _touches[index] = _touches[index] with { Claimed = true };
        }
    }

    private int IndexOf(int id)
    {
        for (int i = 0; i < _count; i++)
        {
            if (_touches[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }
}
