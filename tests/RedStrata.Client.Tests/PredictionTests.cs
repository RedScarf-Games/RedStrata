using System;
using RedStrata.Core.Mathematics;
using RedStrata.Testing;

namespace RedStrata.Client.Tests;

/// <summary>The own player over a bad link: the prediction stays with the server, and what cannot be predicted glides in.</summary>
public sealed class PredictionTests
{
    /// <summary>Walks, turns all the time, turns sharply now and then, stops and jumps.</summary>
    internal static WalkInput Wander(int step, int rate)
    {
        double t = step / (double)rate;
        return new WalkInput
        {
            Yaw = (Math.Sin(t * 0.9) * 2) + (Math.Floor(t / 1.7) * 2.1),
            Forward = t % 7 < 6.3,
            Jump = t % 5 < 0.1,
        };
    }

    private static PlayRig Join(int rate, double loss, out Player player, double clockSpeed = 1, int seed = 1, bool smooth = false)
    {
        var rig = new PlayRig(rate, seed: seed, smooth: smooth);
        rig.SetLink(100, loss, 10);
        Player p = rig.Add("alice", clockSpeed);
        Assert.True(rig.RunUntil(() => p.Body is not null, 10_000), "not playing: " + p.World.State + " " + p.World.CloseReason);
        player = p;
        return rig;
    }

    private static double ServerX(PlayRig rig) => rig.Module.Context.Entities.Get<Walker>(rig.Module.Players[0]).X;

    /// <summary>
    /// The acceptance run: 100 ms round trip, 10 ms jitter, a minute of walking with turns, stops and jumps over uneven ground. The
    /// server repeats an input only when several packets in a row are lost, and a repeat costs only the turn made in that step.
    /// </summary>
    [Test]
    public void OwnMovementIsPredictedUnderLoss()
    {
        Walk(false, [(0, 1), (0.05, 1), (0.05, 2), (0.05, 3), (0.1, 1)]);
    }

    /// <summary>The same on slopes and cliffs.</summary>
    [Test]
    public void OwnMovementOnSmoothLandIsPredicted() => Walk(true, [(0, 1), (0.05, 1), (0.05, 2)]);

    private static void Walk(bool smooth, (double Loss, int Seed)[] links)
    {
        foreach (int rate in new[] { 60, 20 })
        {
            foreach ((double loss, int seed) in links)
            {
                using PlayRig rig = Join(rate, loss, out Player p, seed: seed, smooth: smooth);
                p.Input = s => Wander(s, rate);
                rig.Run(1000); // until the server has the first inputs, the player falls there without a step of the client
                double max = 0, walked = 0;
                int corrected = 0, snapshots = 0;
                Double3 last = p.Body!.State.Position;
                p.Corrected = c =>
                {
                    max = Math.Max(max, c);
                    corrected += c > 0.001 ? 1 : 0;
                    snapshots++;
                };
                p.AfterFrame = () =>
                {
                    walked += (p.Body.State.Position - last).Length;
                    last = p.Body.State.Position;
                };
                rig.Run(60_000);
                string run = $"{rate} ticks, loss {loss}: at most {max:F4} m, {corrected} of {snapshots} snapshots corrected, "
                    + $"{p.World.LastInputSent - p.World.LastInputUsed} steps ahead";
                Console.WriteLine("       " + run);
                Assert.True(max <= 0.05, run);
                Assert.True(walked > 200 && snapshots > rate * 50, run + $", {walked:F0} m walked");
                Assert.Equal(RemoteState.Playing, p.World.State);
            }
        }
    }

    /// <summary>
    /// Clocks of two machines differ. Without an answer the queue on the server would run empty or grow by several inputs in a minute.
    /// </summary>
    [Test]
    public void TheClientFollowsTheClockOfTheServer()
    {
        foreach (double speed in new[] { 0.999, 1.001, 0.99, 1.01 })
        {
            using PlayRig rig = Join(60, 0.05, out Player p, speed);
            p.Input = s => Wander(s, 60);
            rig.Run(3000);
            double max = 0;
            ulong most = 0, fewest = 999;
            p.Corrected = c =>
            {
                max = Math.Max(max, c);
                ulong ahead = p.World.LastInputSent - p.World.LastInputUsed;
                most = Math.Max(most, ahead);
                fewest = Math.Min(fewest, ahead);
            };
            rig.Run(60_000);
            string run = $"clock x {speed}: at most {max:F4} m, {fewest} to {most} steps ahead";
            Console.WriteLine("       " + run);
            Assert.True(max <= 0.05, run);
            Assert.True(most <= 15 && fewest >= 6, run); // 100 ms are 6 steps
        }
    }

    /// <summary>The way through the network can become longer or shorter while playing. That costs a moment, not the connection.</summary>
    [Test]
    public void AChangedDelayIsMadeUpFor()
    {
        using PlayRig rig = Join(60, 0.02, out Player p);
        p.Input = s => Wander(s, 60);
        rig.Run(3000);
        foreach (int delay in new[] { 300, 100, 30 })
        {
            rig.SetLink(delay, 0.02, 10);
            rig.Run(1500);
            double max = 0;
            p.Corrected = c => max = Math.Max(max, c);
            rig.Run(8500);
            ulong ahead = p.World.LastInputSent - p.World.LastInputUsed;
            string run = $"{delay} ms: at most {max:F4} m, {ahead} steps ahead";
            Console.WriteLine("       " + run);
            Assert.True(max <= 0.05, run);
            Assert.True((int)ahead <= (delay * 60 / 1000) + 9, run);
        }
    }

    /// <summary>A hitch of the client is made up; a longer pause is left out. In both cases every later input counts.</summary>
    [Test]
    public void AfterAPauseTheInputsCountAgain()
    {
        foreach (int pause in new[] { 40, 100, 160, 200, 300, 700, 3000 })
        {
            using PlayRig rig = Join(60, 0, out Player p);
            p.Input = s => Wander(s, 60);
            rig.Run(3000);
            p.Paused = true;
            rig.Run(pause);
            p.Paused = false;
            rig.Run(1200);
            double max = 0;
            p.Corrected = c => max = Math.Max(max, c);
            double before = ServerX(rig);
            p.Input = _ => new WalkInput { Yaw = Math.PI / 2, Forward = true };
            rig.Run(3000);
            Assert.True(max <= 0.05, $"pause of {pause} ms: {max:F4} m");
            Assert.True(ServerX(rig) - before > 13, $"pause of {pause} ms: the server moved the player {ServerX(rig) - before:F1} m in 3 s");
        }
    }

    /// <summary>
    /// Around the length where the client changes from making steps up to leaving them out, the server goes on without a stop: the
    /// numbers follow the time in both cases.
    /// </summary>
    [Test]
    public void AShortPauseStopsNothing()
    {
        for (int pause = 120; pause <= 200; pause += 5)
        {
            for (int phase = 0; phase < 17; phase += 4)
            {
                using PlayRig rig = Join(60, 0, out Player p);
                p.Input = _ => new WalkInput { Yaw = Math.PI / 2, Forward = true };
                rig.Run(2000 + phase);
                double x = ServerX(rig);
                p.Paused = true;
                rig.Run(pause);
                p.Paused = false;
                rig.Run(1000);
                double lost = 60 - ((ServerX(rig) - x) / WalkRules.Speed * 60 * 1000 / (1000 + pause));
                Assert.True(lost <= 3, $"pause of {pause} ms, phase {phase}: {lost:F1} of 60 ticks lost");
                double max = 0;
                p.Corrected = c => max = Math.Max(max, c);
                rig.Run(300);
                Assert.True(max < 0.001, max + " m");
            }
        }
    }

    /// <summary>A server that stood still does not play all the inputs of that time afterwards.</summary>
    [Test]
    public void AfterAServerHitchTheClientIsNotLate()
    {
        using PlayRig rig = Join(60, 0, out Player p);
        p.Input = s => Wander(s, 60);
        rig.Run(3000);
        rig.ServerStands = true;
        rig.Run(1500);
        rig.ServerStands = false;
        rig.Run(1000);
        double max = 0;
        p.Corrected = c => max = Math.Max(max, c);
        rig.Run(5000);
        Assert.True(max <= 0.05, max + " m");
        Assert.True(p.World.LastInputSent - p.World.LastInputUsed <= 15, "late by " + (p.World.LastInputSent - p.World.LastInputUsed));
    }

    /// <summary>A push that the client cannot foresee glides in within 0.1 s, and a teleport is shown at once.</summary>
    [Test]
    public void APushGlidesAndATeleportSnaps()
    {
        using PlayRig rig = Join(60, 0.05, out Player p);
        p.Input = _ => new WalkInput { Forward = true };
        rig.Run(2000);
        PredictedBody<Walker, WalkInput> body = p.Body!;
        ref Walker OnServer() => ref rig.Module.Context.Entities.Get<Walker>(rig.Module.Players[0]);
        Assert.Equal(Double3.Zero, body.DrawOffset);

        Double3 drawn = body.DrawPosition;
        double largest = 0;
        long corrected = 0, gone = 0;
        p.Corrected = c =>
        {
            if (c > 0.5) corrected = rig.Sim.NowMs;
        };
        p.AfterFrame = () =>
        {
            largest = Math.Max(largest, Math.Abs(body.DrawPosition.X - drawn.X));
            drawn = body.DrawPosition;
            if (corrected != 0 && gone == 0 && body.DrawOffset == Double3.Zero) gone = rig.Sim.NowMs;
        };
        OnServer().X += 1.5;
        rig.Run(1000);
        Console.WriteLine($"       a push of 1.5 m faded in {gone - corrected} ms, at most {largest:F3} m in a frame of 7 ms");
        Assert.True(corrected != 0 && gone - corrected <= 107, "fade took " + (gone - corrected) + " ms"); // one frame more
        Assert.True(largest < 0.2, "drawn jump of " + largest);
        Assert.True(Math.Abs(OnServer().X - body.State.X) < 0.001);

        OnServer().X += 30;
        bool glides = false;
        double x = body.DrawPosition.X;
        int between = 0;
        p.AfterFrame = () =>
        {
            glides |= body.DrawOffset != Double3.Zero;
            if (body.DrawPosition.X > x + 1 && body.DrawPosition.X < x + 28) between++;
        };
        rig.Run(1000);
        Assert.False(glides);
        Assert.True(between <= 3, between + " frames between the two places"); // the way of the last step
        Assert.True(Math.Abs(OnServer().X - body.State.X) < 0.001);
    }
}
