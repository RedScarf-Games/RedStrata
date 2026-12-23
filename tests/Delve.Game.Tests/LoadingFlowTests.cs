using RedStrata.Testing;

namespace Delve.Game.Tests;

/// <summary>The loading screen of the client, without the client.</summary>
public sealed class LoadingFlowTests
{
    private const double Frame = 1 / 60.0;

    /// <summary>A flow whose world has just been opened, or failed to.</summary>
    private static LoadingFlow Asked()
    {
        var flow = new LoadingFlow();
        Assert.Equal(LoadingStep.Open, flow.Next(Frame, shown: true, open: false, ready: false));
        return flow;
    }

    [Test]
    public void TheWorldOpensOnceAfterTheScreenWasShown()
    {
        var flow = new LoadingFlow();
        Assert.Equal(LoadingStep.Wait, flow.Next(Frame, shown: false, open: false, ready: false), "the frame of the click");
        Assert.Equal(LoadingStep.Open, flow.Next(Frame, shown: true, open: false, ready: false));
        Assert.Equal(LoadingStep.Wait, flow.Next(Frame, shown: true, open: true, ready: false));
        Assert.Equal(LoadingStep.Play, flow.Next(Frame, shown: true, open: true, ready: true));
        Assert.False(flow.TimedOut, "in time");
    }

    [Test]
    public void AFailedOpeningLeavesTheScreen()
    {
        Assert.Equal(LoadingStep.Leave, Asked().Next(Frame, shown: true, open: false, ready: false));
    }

    [Test]
    public void CancelBeforeTheOpeningNeverOpens()
    {
        var flow = new LoadingFlow();
        flow.Cancel();
        Assert.Equal(LoadingStep.Leave, flow.Next(Frame, shown: true, open: false, ready: false));
    }

    [Test]
    public void CancelWinsOverAReadyWorldAndASuspend()
    {
        LoadingFlow flow = Asked();
        Assert.Equal(LoadingStep.Wait, flow.Next(Frame, shown: true, open: true, ready: false));
        flow.Suspend();
        flow.Cancel();
        Assert.Equal(LoadingStep.Leave, flow.Next(Frame, shown: true, open: true, ready: true));
    }

    [Test]
    public void ASlowDeviceEntersAfterTheTimeLimit()
    {
        LoadingFlow flow = Asked();
        double waited = 0.25;
        for (; waited < LoadingFlow.LongestWait; waited += 0.25)
        {
            Assert.Equal(LoadingStep.Wait, flow.Next(0.25, shown: true, open: true, ready: false), $"after {waited} s");
        }

        Assert.False(flow.TimedOut, "not yet");
        Assert.Equal(LoadingStep.Play, flow.Next(0.25, shown: true, open: true, ready: false));
        Assert.True(flow.TimedOut, "reported");
    }

    [Test]
    public void ASuspendAtAnyTimeBeginsPaused()
    {
        var early = new LoadingFlow();
        early.Suspend();
        Assert.Equal(LoadingStep.Open, early.Next(Frame, shown: true, open: false, ready: false), "it still opens");
        Assert.Equal(LoadingStep.Wait, early.Next(Frame, shown: true, open: true, ready: false));
        Assert.Equal(LoadingStep.Pause, early.Next(Frame, shown: true, open: true, ready: true));

        LoadingFlow late = Asked();
        late.Suspend();
        Assert.Equal(LoadingStep.Pause, late.Next(LoadingFlow.LongestWait, shown: true, open: true, ready: false), "also at the time limit");
    }
}
