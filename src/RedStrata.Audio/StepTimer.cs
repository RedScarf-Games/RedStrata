using System;

namespace RedStrata.Audio;

/// <summary>Turns distance walked on the ground into footsteps. The default value never steps.</summary>
public struct StepTimer
{
    private readonly double _stride;
    private double _walked;

    /// <param name="stride">Metres between two steps.</param>
    public StepTimer(double stride)
    {
        if (!double.IsFinite(stride) || stride <= 0) throw new ArgumentOutOfRangeException(nameof(stride));
        _stride = stride;
        _walked = 0;
    }

    /// <summary>
    /// Adds the horizontal distance of this frame. True when a step is due, at most once per call. Leaving the ground
    /// starts the stride again.
    /// </summary>
    public bool Advance(double metres, bool grounded)
    {
        if (!grounded)
        {
            _walked = 0;
            return false;
        }
        if (_stride <= 0 || !double.IsFinite(metres) || metres <= 0) return false;
        _walked += metres;
        if (_walked < _stride) return false;
        _walked %= _stride;
        return true;
    }
}
