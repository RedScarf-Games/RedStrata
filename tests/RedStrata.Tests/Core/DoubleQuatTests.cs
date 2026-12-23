using System;
using RedStrata.Core.Determinism;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;

namespace RedStrata.Tests.Core;

public sealed class DoubleQuatTests
{
    private const double Tolerance = 1e-9;

    [Test]
    public void IdentityLeavesVectorsAndAnglesAlone()
    {
        var v = new Double3(1.5, -2, 3);
        Near(v, DoubleQuat.Identity.Rotate(v));
        Near(Double3.Zero, DoubleQuat.Identity.ToEulerDegrees());
        Assert.Equal(DoubleQuat.Identity, DoubleQuat.FromEulerDegrees(Double3.Zero));
    }

    [Test]
    public void PositiveAnglesFollowTheCameraAxes()
    {
        // Yaw 0 faces +Z and yaw 90 faces +X.
        Near(Double3.UnitZ, Euler(0, 0, 0).Rotate(Double3.UnitZ));
        Near(Double3.UnitX, Euler(0, 90, 0).Rotate(Double3.UnitZ));
        // Positive X tilts +Z down; positive Z turns +X towards +Y.
        Near(new Double3(0, -1, 0), Euler(90, 0, 0).Rotate(Double3.UnitZ));
        Near(Double3.UnitY, Euler(0, 0, 90).Rotate(Double3.UnitX));
    }

    [Test]
    public void MatchesCameraForwardWithNegatedPitch()
    {
        const double yaw = 37, pitch = 21;
        double y = yaw * DetMath.Pi / 180, p = pitch * DetMath.Pi / 180;
        var forward = new Double3(DetMath.Sin(y) * DetMath.Cos(p), DetMath.Sin(p), DetMath.Cos(y) * DetMath.Cos(p));
        Near(forward, Euler(-pitch, yaw, 0).Rotate(Double3.UnitZ));
    }

    [Test]
    public void ProductAppliesRightHandSideFirst()
    {
        DoubleQuat yaw = DoubleQuat.FromAxisAngle(Double3.UnitY, DetMath.HalfPi);
        DoubleQuat pitch = DoubleQuat.FromAxisAngle(Double3.UnitX, DetMath.HalfPi);
        var v = new Double3(0.3, 1.1, -0.7);
        Near(yaw.Rotate(pitch.Rotate(v)), (yaw * pitch).Rotate(v));
        Near(new Double3(0, -1, 0), (yaw * pitch).Rotate(Double3.UnitZ));
        Near(Double3.UnitX, (pitch * yaw).Rotate(Double3.UnitZ));
    }

    [Test]
    public void EulerOrderIsYThenXThenZ()
    {
        DoubleQuat expected = DoubleQuat.FromAxisAngle(Double3.UnitY, DetMath.Pi / 6)
            * DoubleQuat.FromAxisAngle(Double3.UnitX, DetMath.Pi / 4)
            * DoubleQuat.FromAxisAngle(Double3.UnitZ, DetMath.Pi / 3);
        SameRotation(expected, Euler(45, 30, 60), Tolerance);
    }

    [Test]
    public void EulerRoundTripReturnsTheSameAngles()
    {
        for (int x = -89; x <= 89; x += 89 / 4)
        {
            for (int y = -175; y <= 175; y += 25)
            {
                for (int z = -175; z <= 175; z += 25)
                {
                    var degrees = new Double3(x, y, z);
                    Near(degrees, DoubleQuat.FromEulerDegrees(degrees).ToEulerDegrees(), 1e-8);
                }
            }
        }
    }

    [Test]
    public void AnglesOutsideTheRangeKeepTheSameRotation()
    {
        for (int x = -540; x <= 540; x += 45)
        {
            for (int y = -360; y <= 360; y += 45)
            {
                DoubleQuat q = Euler(x, y, 33);
                SameRotation(q, DoubleQuat.FromEulerDegrees(q.ToEulerDegrees()), 1e-7);
            }
        }
    }

    [Test]
    public void GimbalLockPutsTheRotationIntoY()
    {
        for (int sign = -1; sign <= 1; sign += 2)
        {
            DoubleQuat q = Euler(90 * sign, 50, 20);
            Double3 angles = q.ToEulerDegrees();
            Near(new Double3(90 * sign, 50 - 20 * sign, 0), angles, 1e-6);
            SameRotation(q, DoubleQuat.FromEulerDegrees(angles), 1e-7);
        }
    }

    [Test]
    public void NearGimbalLockStaysCloseToTheSameRotation()
    {
        // Inside the gimbal branch Z is dropped, so the error is bounded by the branch width (about 0.002 degrees).
        for (double offset = 1; offset > 1e-7; offset *= 0.5)
        {
            DoubleQuat q = Euler(90 - offset, 10, 170);
            SameRotation(q, DoubleQuat.FromEulerDegrees(q.ToEulerDegrees()), 4e-5);
        }
    }

    [Test]
    public void NormalisedHasUnitLengthAndHandlesDegenerateInput()
    {
        DoubleQuat q = new DoubleQuat(1, 2, 3, 4).Normalized();
        Assert.Near(1, q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W, 1e-12);
        Assert.Equal(DoubleQuat.Identity, default(DoubleQuat).Normalized());
        Assert.Equal(DoubleQuat.Identity, new DoubleQuat(double.NaN, 0, 0, 1).Normalized());
        Assert.Equal(DoubleQuat.Identity, new DoubleQuat(double.PositiveInfinity, 0, 0, 1).Normalized());
    }

    [Test]
    public void ConjugateUndoesTheRotation()
    {
        DoubleQuat q = Euler(12, -130, 77);
        var v = new Double3(4, -5, 6);
        Near(v, q.Conjugate().Rotate(q.Rotate(v)));
        SameRotation(DoubleQuat.Identity, q * q.Conjugate(), Tolerance);
    }

    private static DoubleQuat Euler(double x, double y, double z) => DoubleQuat.FromEulerDegrees(new Double3(x, y, z));

    private static void Near(Double3 expected, Double3 actual, double tolerance = Tolerance)
    {
        Assert.Near(expected.X, actual.X, tolerance);
        Assert.Near(expected.Y, actual.Y, tolerance);
        Assert.Near(expected.Z, actual.Z, tolerance);
    }

    // q and -q are the same rotation, so compare what they do to the axes.
    private static void SameRotation(DoubleQuat expected, DoubleQuat actual, double tolerance)
    {
        Near(expected.Rotate(Double3.UnitX), actual.Rotate(Double3.UnitX), tolerance);
        Near(expected.Rotate(Double3.UnitY), actual.Rotate(Double3.UnitY), tolerance);
        Near(expected.Rotate(Double3.UnitZ), actual.Rotate(Double3.UnitZ), tolerance);
    }
}
