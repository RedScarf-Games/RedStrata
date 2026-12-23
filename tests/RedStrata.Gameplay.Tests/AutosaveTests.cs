using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using RedStrata.Core.Mathematics;
using RedStrata.Hosting;
using RedStrata.Testing;

namespace RedStrata.Gameplay.Tests;

/// <summary>Saves that the steps start, and what they store with the world.</summary>
public static class AutosaveTests
{
    private const ulong Pid = 7;
    private static readonly Double3 Center = new(0.5, Flat.Top, 0.5);
    private static readonly Int3 Ground = new(0, Flat.Top - 1, 0);

    [Test]
    public static void TheStepsSaveWorldAndPlayerTogether()
    {
        using var test = new TestWorld { StepsPerSecond = 20 };
        using GameWorld world = GameWorld.Open(test.Options() with { AutosaveSeconds = 1 });
        int raised = 0;
        world.Saving += () => world.Hosted.StagePlayerRecord(Pid, [(byte)++raised]);
        world.LoadArea(Center);
        world.Voxels.Excavate(Ground);
        for (int i = 0; i < 19; i++) world.Step(Center);
        Assert.Equal(0, raised);
        Assert.Equal(default, world.LastSave);
        Assert.Equal(19L, world.StepsSinceSave);
        world.Step(Center);
        Assert.Equal(1, raised);
        Assert.Equal(0L, world.StepsSinceSave);
        FinishSave(world);
        Assert.Equal(new SaveReport(1, 0, null), world.LastSave);
        Assert.Equal(0, world.Hosted.UnsavedRegionCount);
        Assert.Equal(0, world.Hosted.StagedPlayerCount);

        Assert.True(world.Save().Ok);
        Assert.Equal(2, raised, "an explicit save asks for the player as well");
        Assert.Equal(0L, world.StepsSinceSave);
        for (int i = 0; i < 19; i++) world.Step(Center);
        Assert.Equal(2, raised, "and the time starts again");
        world.Step(Center);
        Assert.Equal(3, raised);
        world.Dispose();
        Assert.Equal(4, raised);

        using GameWorld reopened = test.Open();
        Assert.True(reopened.Hosted.TryReadPlayerRecord(Pid, out byte[]? record) && record![0] == 4);
        reopened.LoadArea(Center);
        Assert.True(reopened.Voxels.Cell(Ground).Material.IsAir);
    }

    [Test]
    public static void ZeroTurnsItOffAndBadValuesAreRefused()
    {
        using var test = new TestWorld { StepsPerSecond = 1 };
        Assert.Throws<ArgumentOutOfRangeException>(() => GameWorld.Open(test.Options() with { AutosaveSeconds = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => GameWorld.Open(test.Options() with { AutosaveSeconds = 86_401 }));
        using GameWorld world = GameWorld.Open(test.Options() with { AutosaveSeconds = 0 });
        world.Saving += () => throw new InvalidOperationException("not expected");
        world.LoadArea(Center);
        world.Voxels.Excavate(Ground);
        for (int i = 0; i < 200; i++) world.Step(Center);
        Assert.Equal(1, world.Hosted.UnsavedRegionCount);
        Assert.Equal(0, test.Log.Lines.Count);
        Assert.Equal(200L, world.StepsSinceSave);
    }

    [Test]
    public static void AFailureIsToldAndTheNextSaveRecovers()
    {
        var files = new FaultyFileSystem();
        using var test = new TestWorld { Files = files, StepsPerSecond = 10 };
        using GameWorld world = GameWorld.Open(test.Options() with { AutosaveSeconds = 1 });
        world.Saving += () => world.Hosted.StagePlayerRecord(Pid, [1]);
        world.LoadArea(Center);
        world.Voxels.Excavate(Ground);
        files.WriteError = new IOException("test: disk full");
        for (int save = 0; save < 3; save++)
        {
            for (int i = 0; i < 10; i++) world.Step(Center);
            FinishSave(world);
        }

        Assert.False(world.LastSave.Ok);
        Assert.Equal(1, world.LastSave.Unsaved);
        Assert.True(world.LastSave.Error!.Contains("1 player record could not be written", StringComparison.Ordinal), world.LastSave.Error);
        Assert.Equal(1, test.Log.Count("The world could not be saved"));
        Assert.Equal(1, test.Log.Count("player record"));

        files.WriteError = null;
        for (int i = 0; i < 10; i++) world.Step(Center);
        FinishSave(world);
        Assert.True(world.LastSave.Ok, world.LastSave.Error);
        Assert.Equal((0, 0), (world.Hosted.UnsavedRegionCount, world.Hosted.StagedPlayerCount));
    }

    /// <summary>An error in the handler of the game costs its part only.</summary>
    [Test]
    public static void AnErrorInTheHandlerDoesNotStopTheSave()
    {
        using var test = new TestWorld();
        using GameWorld world = test.Open();
        Action broken = () => throw new InvalidOperationException("test: no player");
        Action nested = () => world.Save();
        world.LoadArea(Center);
        foreach (Action handler in new[] { broken, nested })
        {
            world.Saving += handler;
            world.Voxels.Excavate(handler == broken ? Ground : Ground + new Int3(1, 0, 0));
            SaveReport report = world.Save();
            Assert.False(report.Ok);
            Assert.Equal((1, 0), (report.Written, report.Unsaved));
            world.Saving -= handler;
        }

        Assert.True(world.Save().Ok);
    }

    private static void FinishSave(GameWorld world)
    {
        var limit = Stopwatch.StartNew();
        do
        {
            Assert.True(limit.Elapsed.TotalSeconds < 20, "the save does not end");
            Thread.Sleep(20); // the disk gets its time, and few steps pass until the next save
            world.Step(Center);
        }
        while (world.Hosted.IsSaving);
    }
}
