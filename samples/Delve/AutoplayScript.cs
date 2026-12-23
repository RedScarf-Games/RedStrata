using Delve.Game;

namespace Delve;

/// <summary>Time-scripted player used by --autoplay: settles, digs straight down for a few seconds, then walks and turns.</summary>
public sealed class AutoplayScript
{
    private const double DigStart = 1.0;
    private const double DigEnd = 7.0;
    private const double WalkEnd = 10.0;

    /// <summary>Absolute yaw in radians after the last step.</summary>
    public double Yaw { get; private set; }

    /// <summary>Absolute pitch in radians after the last step.</summary>
    public double Pitch { get; private set; } = -0.35;

    /// <summary>Computes the input for elapsed time <paramref name="t"/> seconds.</summary>
    public PlayerInput Step(double t)
    {
        bool digging = t >= DigStart && t < DigEnd;
        bool walking = t >= DigEnd && t < WalkEnd;
        Pitch = digging ? -1.5 : -0.35;
        Yaw = walking ? 0.8 * (t - DigEnd) : (t >= WalkEnd ? 0.8 * (WalkEnd - DigEnd) : 0.0);
        return new PlayerInput(Yaw, Pitch, walking, false, false, false, false, false, Attack: digging);
    }
}
