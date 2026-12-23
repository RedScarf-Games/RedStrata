using System;

namespace RedStrata.Physics.Character;

/// <summary>Tunable, immutable-after-construction parameters for a <see cref="CharacterController"/>.</summary>
public sealed class CharacterSettings
{
    /// <summary>Box width along X and Z, in meters.</summary>
    public double Width { get; init; } = 0.6;
    /// <summary>Box height, in meters.</summary>
    public double Height { get; init; } = 1.8;
    /// <summary>Maximum vertical rise that is climbed automatically while walking.</summary>
    public double StepHeight { get; init; } = 0.6;
    /// <summary>Maximum distance the character is pulled down to stay on the ground.</summary>
    public double GroundSnap { get; init; } = 0.6;
    /// <summary>Downward acceleration, in m/s².</summary>
    public double Gravity { get; init; } = 9.8;
    /// <summary>Initial upward speed on jump, in m/s.</summary>
    public double JumpSpeed { get; init; } = 5.0;
    /// <summary>Horizontal walking speed at full input, in m/s.</summary>
    public double WalkSpeed { get; init; } = 4.3;
    /// <summary>Speed at full input in flying and noclip modes, in m/s.</summary>
    public double FlySpeed { get; init; } = 10.0;
    /// <summary>Speed at full input while swimming, in m/s.</summary>
    public double SwimSpeed { get; init; } = 2.5;
    /// <summary>Rate at which swimming velocity approaches its target, per second.</summary>
    public double SwimDamping { get; init; } = 6.0;

    public void Validate()
    {
        if (!(Width > 0) || !(Height > 0)) throw new ArgumentOutOfRangeException(nameof(Width), "Box must have positive size.");
        if (StepHeight < 0 || GroundSnap < 0) throw new ArgumentOutOfRangeException(nameof(StepHeight), "Step and snap must be non-negative.");
        if (Gravity < 0 || JumpSpeed < 0 || WalkSpeed < 0 || FlySpeed < 0 || SwimSpeed < 0 || SwimDamping < 0)
            throw new ArgumentOutOfRangeException(nameof(Gravity), "Speeds and rates must be non-negative.");
    }
}
