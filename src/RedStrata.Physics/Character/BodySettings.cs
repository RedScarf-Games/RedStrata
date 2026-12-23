using System;

namespace RedStrata.Physics.Character;

/// <summary>
/// One kind of body moved by a <see cref="BodyMover"/>: a mob, an item, an arrow. Metres and seconds. The mover throws for
/// invalid values.
/// </summary>
/// <param name="HalfWidth">Half of the width along X and Z, 0.01 to 16.</param>
/// <param name="Height">Height above the feet, 0.01 to 16.</param>
public sealed record BodySettings(double HalfWidth, double Height)
{
    /// <summary>Downward acceleration outside fluids.</summary>
    public double Gravity { get; init; } = 20;

    /// <summary>Largest falling speed, up to <see cref="BodyMover.TopSpeed"/>.</summary>
    public double MaxFallSpeed { get; init; } = 40;

    /// <summary>Ledge height that is climbed while moving. The same drop is followed without falling. 0 for items.</summary>
    public double StepHeight { get; init; } = 0.6;

    /// <summary>
    /// How fast a body on the ground loses its horizontal speed: the share per second, continuously. 0 keeps it, for bodies
    /// whose rules set the velocity every step.
    /// </summary>
    public double GroundFriction { get; init; }

    /// <summary>How fast a fluid pulls the velocity to rest, and upwards to <see cref="FloatSpeed"/>. 0: the fluid carries without slowing.</summary>
    public double FluidDrag { get; init; } = 3;

    /// <summary>Rise speed that a body reaches in a fluid. Negative sinks.</summary>
    public double FloatSpeed { get; init; } = 0.7;

    internal void Validate()
    {
        Require(HalfWidth >= 0.01 && HalfWidth <= 16, nameof(HalfWidth)); // a sweep takes steps of the smallest side
        Require(Height >= 0.01 && Height <= 16, nameof(Height));
        Require(Gravity >= 0 && double.IsFinite(Gravity), nameof(Gravity));
        Require(MaxFallSpeed > 0 && MaxFallSpeed <= BodyMover.TopSpeed, nameof(MaxFallSpeed));
        Require(StepHeight >= 0 && StepHeight <= 16, nameof(StepHeight));
        Require(GroundFriction >= 0 && double.IsFinite(GroundFriction), nameof(GroundFriction));
        Require(FluidDrag >= 0 && double.IsFinite(FluidDrag), nameof(FluidDrag));
        Require(Math.Abs(FloatSpeed) <= BodyMover.TopSpeed, nameof(FloatSpeed));
    }

    private static void Require(bool ok, string name)
    {
        if (!ok) throw new ArgumentOutOfRangeException(name, "The body setting is out of range.");
    }
}
