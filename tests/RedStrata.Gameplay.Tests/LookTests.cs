using System;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;

namespace RedStrata.Gameplay.Tests;

public static class LookTests
{
    [Test]
    public static void SensitivityCanChangeDuringPlay()
    {
        using var test = new TestWorld();
        using GameWorld world = test.Open();
        var start = new Double3(0.5, Flat.Top, 0.5);
        var player = new Player(world, start, new PlayerSettings { LookSensitivity = 0.01 });
        Assert.Equal(0.01, player.LookSensitivity);
        player.Look(-10, 0);
        Assert.Near(0.1, player.Yaw, 1e-12);
        player.LookSensitivity = 0.02;
        player.Look(-10, -5);
        Assert.Near(0.3, player.Yaw, 1e-12);
        Assert.Near(0.1, player.Pitch, 1e-12);
        player.LookSensitivity = 0;
        player.Look(100, 100);
        Assert.Near(0.3, player.Yaw, 1e-12);
        foreach (double bad in new[] { -0.01, double.NaN, double.PositiveInfinity })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => player.LookSensitivity = bad);
            Assert.Throws<ArgumentOutOfRangeException>(() => new Player(world, start, new PlayerSettings { LookSensitivity = bad }));
        }

        Assert.Equal(0.0, player.LookSensitivity);
    }
}
