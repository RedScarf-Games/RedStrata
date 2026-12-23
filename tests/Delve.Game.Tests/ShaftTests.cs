using RedStrata.Testing;

namespace Delve.Game.Tests;

public static class ShaftTests
{
    [Test]
    public static void DiggingStraightDownLowersThePlayer()
    {
        using DelveGame g = TestWorld.Open(3);
        TestWorld.Idle(g, 1.0, 0, -1.5);
        double startY = g.Player.Feet.Y;
        int dug = 0;
        for (int i = 0; i < 6; i++)
        {
            TestWorld.Idle(g, 0.1, 0, -1.5);
            Assert.True(g.Target.Valid, "target valid when looking down, dig " + i);
            if (g.TryDig()) dug++;
            TestWorld.Idle(g, 0.6, 0, -1.5);
        }
        Assert.Equal(6, dug);
        Assert.True(g.Player.Feet.Y <= startY - 5.0, "feet " + g.Player.Feet.Y + " start " + startY);
    }
}
