using RedStrata.Testing;

namespace Delve.Game.Tests;

/// <summary>Tests for survival rules and the RNG.</summary>
public sealed class SurvivalTests
{
    private static VitalsInput Idle(double y = 0, bool ground = true) =>
        new(y, ground, false, false, false, false, false);

    private static double Fall(double height)
    {
        PlayerVitals v = PlayerVitals.Fresh();
        SurvivalRules.Step(ref v, Idle(height, false), 0.05, out _);
        SurvivalRules.Step(ref v, Idle(0, true), 0.05, out double dmg);
        return dmg;
    }

    [Test]
    public void FallDamageThresholds()
    {
        Assert.Equal(0.0, Fall(3));
        Assert.Equal(7.0, Fall(10));
        Assert.Equal(0.0, SurvivalRules.FallDamage(-5));
    }

    [Test]
    public void SprintingDrainsFaster()
    {
        PlayerVitals a = PlayerVitals.Fresh();
        PlayerVitals b = PlayerVitals.Fresh();
        for (int t = 0; t < 600; t++)
        {
            SurvivalRules.Step(ref a, Idle(), 0.1, out _);
            SurvivalRules.Step(ref b, new VitalsInput(0, true, false, false, false, true, true), 0.1, out _);
        }
        double ta = a.Hunger + a.Saturation;
        double tb = b.Hunger + b.Saturation;
        Assert.True(tb < ta);
    }

    [Test]
    public void RegenWhenFed()
    {
        PlayerVitals v = PlayerVitals.Fresh();
        v.Health = 10;
        for (int t = 0; t < 45; t++)
        {
            SurvivalRules.Step(ref v, Idle(), 0.1, out _);
        }
        Assert.True(v.Health >= 11);
    }

    [Test]
    public void AirRunsOutThenDrowns()
    {
        PlayerVitals v = PlayerVitals.Fresh();
        var inp = new VitalsInput(0, false, true, true, false, false, false);
        double total = 0;
        for (int t = 0; t < 90; t++)
        {
            SurvivalRules.Step(ref v, inp, 0.1, out double d);
            total += d;
        }
        Assert.True(total == 0.0);
        for (int t = 0; t < 50; t++)
        {
            SurvivalRules.Step(ref v, inp, 0.1, out double d);
            total += d;
        }
        Assert.True(total >= 4.0);
        Assert.Equal(0.0, v.Air);
    }

    [Test]
    public void LavaDamageRate()
    {
        PlayerVitals v = PlayerVitals.Fresh();
        var inp = new VitalsInput(0, false, true, false, true, false, false);
        double total = 0;
        for (int t = 0; t < 20; t++)
        {
            SurvivalRules.Step(ref v, inp, 0.1, out double d);
            total += d;
        }
        Assert.Equal(16.0, total);
    }

    [Test]
    public void EatRespectsFullHunger()
    {
        DelveContent c = DelveContent.Create();
        ItemDef meat = c.Item(new ItemId(DelveItems.CookedMeat));
        PlayerVitals v = PlayerVitals.Fresh();
        Assert.False(SurvivalRules.Eat(ref v, meat));
        v.Hunger = 5;
        v.Saturation = 0;
        Assert.True(SurvivalRules.Eat(ref v, meat));
        Assert.Equal(13.0, v.Hunger);
        Assert.True(v.Saturation <= v.Hunger);
        ItemDef notFood = c.Item(c.Tool(ToolKind.Pickaxe, ToolTier.Wood));
        v.Hunger = 1;
        Assert.False(SurvivalRules.Eat(ref v, notFood));
    }

    [Test]
    public void ApplyDamageKills()
    {
        PlayerVitals v = PlayerVitals.Fresh();
        Assert.False(SurvivalRules.ApplyDamage(ref v, 19));
        Assert.True(SurvivalRules.ApplyDamage(ref v, 1));
    }

    [Test]
    public void RngDeterministicAndInRange()
    {
        var a = new DelveRng(42);
        var b = new DelveRng(42);
        for (int i = 0; i < 50; i++)
        {
            Assert.Equal(a.Next(), b.Next());
        }
        var r = DelveRng.For(1, 100, 7);
        for (int i = 0; i < 500; i++)
        {
            int n = r.Below(5);
            Assert.True(n >= 0 && n < 5);
            double u = r.Unit();
            Assert.True(u >= 0 && u < 1);
        }
    }
}
