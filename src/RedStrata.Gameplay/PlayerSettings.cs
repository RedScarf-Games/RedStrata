using System;

namespace RedStrata.Gameplay;

/// <summary>Body and movement of a <see cref="Player"/>. Metres and seconds.</summary>
public sealed record PlayerSettings
{
    /// <summary>Body width along X and Z.</summary>
    public double Width { get; init; } = 0.6;

    /// <summary>Body height.</summary>
    public double Height { get; init; } = 1.8;

    /// <summary>Eye height above the feet.</summary>
    public double EyeHeight { get; init; } = 1.62;

    /// <summary>Ledge height that is climbed without a jump. The same drop is followed without falling.</summary>
    public double StepHeight { get; init; } = 0.6;

    /// <summary>Downward acceleration.</summary>
    public double Gravity { get; init; } = 20;

    /// <summary>Upward speed of a jump.</summary>
    public double JumpSpeed { get; init; } = 7;

    /// <summary>Upper bound of the speed given to <see cref="Player.Step"/>.</summary>
    public double MaxSpeed { get; init; } = 10;

    /// <summary>Upper bound of the speed in a fluid.</summary>
    public double SwimSpeed { get; init; } = 2.5;

    /// <summary>Radians of turn per mouse count, 0 or above. First value of <see cref="Player.LookSensitivity"/>.</summary>
    public double LookSensitivity { get; init; } = 0.0025;

    internal void Validate()
    {
        Require(Width > 0 && double.IsFinite(Width), nameof(Width));
        Require(Height > 0 && double.IsFinite(Height), nameof(Height));
        Require(double.IsFinite(EyeHeight), nameof(EyeHeight));
        Require(StepHeight >= 0 && double.IsFinite(StepHeight), nameof(StepHeight));
        Require(Gravity >= 0 && double.IsFinite(Gravity), nameof(Gravity));
        Require(JumpSpeed >= 0 && JumpSpeed <= Player.TopSpeed, nameof(JumpSpeed));
        Require(MaxSpeed >= 0 && MaxSpeed <= Player.TopSpeed, nameof(MaxSpeed));
        Require(SwimSpeed >= 0 && SwimSpeed <= Player.TopSpeed, nameof(SwimSpeed));
        Require(LookSensitivity >= 0 && double.IsFinite(LookSensitivity), nameof(LookSensitivity));
    }

    private static void Require(bool ok, string name)
    {
        if (!ok) throw new ArgumentOutOfRangeException(name, "The player setting is out of range.");
    }
}
