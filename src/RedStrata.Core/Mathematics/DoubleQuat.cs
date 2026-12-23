using System;
using RedStrata.Core.Determinism;

namespace RedStrata.Core.Mathematics;

/// <summary>
/// Double-precision rotation quaternion, computed with <see cref="DetMath"/> so results match on every platform.
/// Right-handed with Y up: positive rotation about Y turns +Z towards +X, and positive rotation about X tilts +Z down.
/// Rotations assume a unit quaternion. <c>default</c> is not a valid rotation; use <see cref="Identity"/>.
/// </summary>
public readonly record struct DoubleQuat(double X, double Y, double Z, double W)
{
    private const double DegreesToRadians = DetMath.Pi / 180.0;
    private const double RadiansToDegrees = 180.0 / DetMath.Pi;
    private const double GimbalThreshold = 1 - 1e-10; // within about 0.001 degrees of +-90

    /// <summary>No rotation.</summary>
    public static DoubleQuat Identity => new(0, 0, 0, 1);

    /// <summary>Rotation of <paramref name="radians"/> about <paramref name="unitAxis"/>, which must have length one.</summary>
    public static DoubleQuat FromAxisAngle(Double3 unitAxis, double radians)
    {
        double half = radians * 0.5;
        double sin = DetMath.Sin(half);
        return new DoubleQuat(unitAxis.X * sin, unitAxis.Y * sin, unitAxis.Z * sin, DetMath.Cos(half));
    }

    /// <summary>Rotation from Euler degrees, composed as <c>qY * qX * qZ</c> (Z is applied first, Y last).</summary>
    public static DoubleQuat FromEulerDegrees(Double3 degrees)
    {
        DoubleQuat x = FromAxisAngle(Double3.UnitX, degrees.X * DegreesToRadians);
        DoubleQuat y = FromAxisAngle(Double3.UnitY, degrees.Y * DegreesToRadians);
        DoubleQuat z = FromAxisAngle(Double3.UnitZ, degrees.Z * DegreesToRadians);
        return (y * x * z).Normalized();
    }

    /// <summary>
    /// Euler degrees in the order of <see cref="FromEulerDegrees"/>: X in [-90, 90], Y and Z in [-180, 180].
    /// When X is at +-90 (gimbal lock) Z is reported as 0 and Y carries the whole remaining rotation.
    /// </summary>
    public Double3 ToEulerDegrees()
    {
        DoubleQuat q = Normalized();
        double m10 = 2 * (q.X * q.Y + q.W * q.Z);
        double m11 = 1 - 2 * (q.X * q.X + q.Z * q.Z);
        double m12 = 2 * (q.Y * q.Z - q.W * q.X);

        double x = DetMath.Atan2(-m12, Math.Sqrt(m10 * m10 + m11 * m11));
        double y;
        double z;
        if (Math.Abs(m12) > GimbalThreshold)
        {
            double m00 = 1 - 2 * (q.Y * q.Y + q.Z * q.Z);
            double m20 = 2 * (q.X * q.Z - q.W * q.Y);
            y = DetMath.Atan2(-m20, m00);
            z = 0;
        }
        else
        {
            double m02 = 2 * (q.X * q.Z + q.W * q.Y);
            double m22 = 1 - 2 * (q.X * q.X + q.Y * q.Y);
            y = DetMath.Atan2(m02, m22);
            z = DetMath.Atan2(m10, m11);
        }

        // Adding 0.0 turns -0.0 into 0.0, so files never contain "-0".
        return new Double3(x * RadiansToDegrees + 0.0, y * RadiansToDegrees + 0.0, z * RadiansToDegrees + 0.0);
    }

    /// <summary>Rotates a vector.</summary>
    public Double3 Rotate(Double3 v)
    {
        var axis = new Double3(X, Y, Z);
        Double3 t = 2 * Double3.Cross(axis, v);
        return v + W * t + Double3.Cross(axis, t);
    }

    /// <summary>The inverse rotation of a unit quaternion.</summary>
    public DoubleQuat Conjugate() => new(-X, -Y, -Z, W);

    /// <summary>This quaternion scaled to length one; <see cref="Identity"/> when the length is zero or not finite.</summary>
    public DoubleQuat Normalized()
    {
        double length = Math.Sqrt(X * X + Y * Y + Z * Z + W * W);
        if (!(length > 0) || !double.IsFinite(length))
        {
            return Identity;
        }

        return new DoubleQuat(X / length, Y / length, Z / length, W / length);
    }

    /// <summary>Composes two rotations: the result applies <paramref name="b"/> first, then <paramref name="a"/>.</summary>
    public static DoubleQuat operator *(DoubleQuat a, DoubleQuat b) => new(
        a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
        a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
        a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
        a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);
}
