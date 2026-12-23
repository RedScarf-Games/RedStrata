using System;
using RedStrata.Platform;
using RedStrata.Testing;

namespace RedStrata.App.Tests;

public sealed class GovernorTests
{
    private const double Dt = 1.0 / 30;

    private static void Run(ViewGovernor governor, double seconds, double frame, ThermalLevel thermal = ThermalLevel.None)
    {
        for (int i = 0; i < (int)Math.Round(seconds / Dt); i++)
        {
            governor.Update(frame, Dt, thermal);
        }
    }

    [Test]
    public void StartsAtTheMaximumAndThirtyFrames()
    {
        var g = new ViewGovernor(3, 6);
        Assert.Equal(6, g.Radius);
        Assert.Equal(30, g.FrameRate);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ViewGovernor(0, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ViewGovernor(5, 4));
    }

    [Test]
    public void StepsDownWhileOverBudgetAndStopsAtTheMinimum()
    {
        var g = new ViewGovernor(3, 6);
        Run(g, 2.5, 0.05);
        Assert.Equal(6, g.Radius);
        Run(g, 1.5, 0.05);
        Assert.Equal(5, g.Radius);
        Run(g, 30, 0.05);
        Assert.Equal(3, g.Radius);
    }

    [Test]
    public void OneLongFrameDoesNotCount()
    {
        var g = new ViewGovernor(3, 6);
        for (int i = 0; i < 20; i++)
        {
            Run(g, 5, 0.02);
            g.Update(5, 5, ThermalLevel.None);
        }

        Assert.Equal(6, g.Radius);
    }

    [Test]
    public void StepsUpOnlyWithHeadroomForThirtySeconds()
    {
        var g = new ViewGovernor(3, 6);
        g.StepDown();
        g.StepDown();
        Run(g, 60, 0.03); // In budget, but with less than a quarter spare.
        Assert.Equal(4, g.Radius);
        Run(g, 29, 0.01);
        Assert.Equal(4, g.Radius);
        Run(g, 2, 0.01);
        Assert.Equal(5, g.Radius);
        Run(g, 120, 0.01);
        Assert.Equal(6, g.Radius);
    }

    [Test]
    public void HeatStepsDownSlowlyAndNeverUp()
    {
        var g = new ViewGovernor(2, 8);
        Run(g, 4, 0.01, ThermalLevel.Moderate);
        Assert.Equal(7, g.Radius);
        Run(g, 25, 0.01, ThermalLevel.Moderate);
        Assert.Equal(7, g.Radius);
        Run(g, 10, 0.01, ThermalLevel.Moderate);
        Assert.Equal(6, g.Radius);
        Assert.Equal(30, g.FrameRate);
        g.Update(0.01, Dt, ThermalLevel.Severe);
        Assert.Equal(24, g.FrameRate);
        Run(g, 40, 0.01);
        Assert.Equal(7, g.Radius);
    }

    [Test]
    public void BadTimesAreIgnored()
    {
        var g = new ViewGovernor(3, 6);
        for (int i = 0; i < 1000; i++)
        {
            g.Update(double.NaN, Dt, ThermalLevel.None);
            g.Update(0.05, double.NaN, ThermalLevel.None);
            g.Update(double.PositiveInfinity, Dt, ThermalLevel.None);
            g.Update(-1, -1, ThermalLevel.None);
        }

        Assert.Equal(6, g.Radius);
    }

    [Test]
    public void AHigherFrameRateHasASmallerBudget()
    {
        var governor = new ViewGovernor(3, 8, 60);
        Assert.Equal(60, governor.FrameRate);
        for (int i = 0; i < 100; i++)
        {
            governor.Update(0.025, 0.05, ThermalLevel.None); // Enough for 30, not for 60.
        }

        Assert.Equal(7, governor.Radius);
        governor.Update(0.01, 0.05, ThermalLevel.Severe);
        Assert.Equal(24, governor.FrameRate);
    }
}
