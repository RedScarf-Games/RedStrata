using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.IO;
using RedStrata.Platform;
using RedStrata.Testing;

namespace RedStrata.App.Tests;

/// <summary>What the platform gives to a game, and what the system does to it.</summary>
public sealed class SuspendTests
{
    private sealed class App : GameApp
    {
        public App(ILogSink? sink = null) : base(new GameSettings { Title = "Test", StepsPerSecond = 0, LogSink = sink, LogDirectory = "" }) => CreateGraphics = _ => null;

        public FakeWindow Fake { get; } = new() { PumpTime = 0.125 };

        public List<string> Calls { get; } = new();

        /// <summary>Runs in every callback, with its name.</summary>
        public Action<string>? On { get; set; }

        public new GamePlatform Platform => base.Platform;

        public new LaunchOptions Launch => base.Launch;

        public new Logger Log => base.Log;

        public new InputMap Input => base.Input;

        public new void Quit() => base.Quit();

        public new void RequestScreenshot(string path) => base.RequestScreenshot(path);

        protected override void OnLoad() => Note("load");

        protected override void OnFrame(double dt) => Note("frame");

        protected override void OnSuspend() => Note("suspend");

        protected override void OnResume() => Note("resume");

        protected override void OnMemoryLow(bool critical) => Note(critical ? "critical" : "low");

        protected override void OnGraphicsReset() => Note("reset");

        protected override void OnExit() => Note("exit");

        private void Note(string name)
        {
            Calls.Add(name);
            On?.Invoke(name);
        }
    }

    private sealed class ListSink : ILogSink
    {
        public List<string> Lines { get; } = new();

        public void Write(LogLevel level, string category, string message, Exception? error) => Lines.Add($"{level} {message} {error?.Message}".TrimEnd());
    }

    private static GamePlatform PlatformOf(App app, string data = "", ILogSink? log = null) => new()
    {
        Name = "test",
        CreateWindow = _ => app.Fake,
        Assets = new ReadOnlyFolder(AppContext.BaseDirectory),
        DataDirectory = data,
        Log = log,
    };

    /// <summary>Runs until the frame after the last system event. Returns the callbacks and the exit code.</summary>
    private static string Run(App app, params Action<IWindowLifecycle>[] events)
    {
        int frames = 0;
        Action<string>? also = app.On;
        app.On = name =>
        {
            if (name == "frame" && ++frames <= events.Length)
            {
                app.Fake.System(events[frames - 1]);
            }
            else if (name == "frame")
            {
                app.Quit();
            }

            also?.Invoke(name);
        };
        int code = app.Run(PlatformOf(app), []);
        return $"{string.Join(' ', app.Calls)} {code}";
    }

    [Test]
    public void SystemEventsArriveInOrderBetweenFrames()
    {
        string calls = Run(new App(), w =>
        {
            w.Suspending();
            w.GraphicsReset();
            w.Resumed();
        }, w => w.MemoryLow(false), w => w.MemoryLow(true));
        Assert.Equal("load frame suspend reset resume frame low frame critical frame exit 0", calls);
    }

    [Test]
    public void NothingIsHeldDuringASuspension()
    {
        var app = new App();
        InputAction walk = app.Input.Bind(Key.W), map = app.Input.BindAlways(Key.M);
        app.Fake.Press(Key.W);
        app.Fake.Press(Key.M);
        string held = "";
        app.On = name => held += name is "frame" or "suspend" ? $"{name} {walk.Held} {walk.Pressed} {map.Held} {map.Pressed}, " : "";
        Run(app, w => w.Suspending());
        Assert.True(held.StartsWith("frame True True True True, suspend False False False False, ", StringComparison.Ordinal), held);
    }

    [Test]
    public void AFailedSaveDoesNotStopTheGame()
    {
        var sink = new ListSink();
        var app = new App(sink) { On = name => _ = name == "suspend" ? throw new IOException("disk full") : 0 };
        Assert.Equal("load frame suspend resume frame suspend frame exit 0", Run(app, w =>
        {
            w.Suspending();
            w.Resumed();
        }, w => w.Suspending()));
        Assert.Equal(2, sink.Lines.Count);
        Assert.Equal("Error The game could not save before it was suspended. disk full", sink.Lines[0]);
    }

    [Test]
    public void OtherErrorsEndTheGameButNeverReachTheWindow()
    {
        foreach (string failing in new[] { "resume", "low", "reset" })
        {
            var sink = new ListSink();
            var app = new App(sink) { On = name => _ = name == failing ? throw new InvalidOperationException(failing) : 0 };
            bool returned = false;
            string calls = Run(app, w =>
            {
                w.Resumed();
                w.MemoryLow(false);
                w.GraphicsReset();
                w.Suspending(); // Still saves.
                returned = true;
            });
            Assert.True(returned);
            Assert.Equal("load frame resume low reset suspend 1", calls);
            Assert.Equal($"Error The game stopped because of an error. {failing}", string.Join('|', sink.Lines));
        }
    }

    [Test]
    public void TheWindowHasAListenerOnlyWhileTheGameRuns()
    {
        var app = new App();
        var listening = new List<string>();
        app.On = name => listening.Add($"{name} {app.Fake.Lifecycle is not null}");
        app.Fake.System(w => w.Suspending()); // Arrives in the first pump, after OnLoad.
        Assert.Equal("load suspend frame exit 0", Run(app));
        Assert.Equal("load False, suspend True, frame True, exit False", string.Join(", ", listening));
    }

    [Test]
    public void SavesAndPicturesGoToTheDataDirectory()
    {
        string data = Path.Combine(Path.GetTempPath(), "rs-app-" + Guid.NewGuid().ToString("N"));
        try
        {
            var app = new App();
            app.On = name =>
            {
                if (name == "frame")
                {
                    app.RequestScreenshot("shots/asked.png");
                    app.Quit();
                }
            };
            Assert.Equal(0, app.Run(PlatformOf(app, data), ["--save", "world", "--screenshot", "last.bmp"]));
            Assert.Equal(Path.Combine(data, "world"), app.Launch.SaveDirectory);
            Assert.True(File.Exists(Path.Combine(data, "last.bmp")) && File.Exists(Path.Combine(data, "shots", "asked.png")));
            Assert.Equal("test", app.Platform.Name);
        }
        finally
        {
            if (Directory.Exists(data))
            {
                Directory.Delete(data, true);
            }
        }
    }

    [Test]
    public void DataPathJoinsOnlyRelativePaths()
    {
        var app = new App();
        string root = Path.GetFullPath("data"), absolute = Path.GetFullPath("elsewhere");
        Assert.Equal("a/b", PlatformOf(app).DataPath("a/b"));
        Assert.Equal(absolute, PlatformOf(app).DataPath(absolute));
        GamePlatform platform = PlatformOf(app, "data");
        Assert.Equal(root, platform.DataDirectory);
        Assert.Equal(Path.Combine(root, "a/b"), platform.DataPath("a/b"));
        Assert.Equal(absolute, platform.DataPath(absolute));
        Assert.Equal(platform.DataPath("a"), platform.DataPath(platform.DataPath("a")));
        Assert.Throws<ArgumentException>(() => platform.DataPath(" "));
    }

    [Test]
    public void BadPlatformsAreRefused()
    {
        GamePlatform good = PlatformOf(new App());
        Assert.Throws<ArgumentException>(() => _ = good with { Name = " " });
        Assert.Throws<ArgumentNullException>(() => _ = good with { CreateWindow = null! });
        Assert.Throws<ArgumentNullException>(() => _ = good with { Assets = null! });
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = good with { WorkerThreads = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = good with { WorkerThreads = 17 });
        Assert.Throws<ArgumentNullException>(() => new App().Run((GamePlatform)null!, []));
        Assert.Throws<ArgumentNullException>(() => new App().Run((Func<GameWindowOptions, IGameWindow>)null!, []));
    }

    [Test]
    public void TheLogOfThePlatformIsUsedUnlessTheGameHasOne()
    {
        ListSink platform = new(), own = new();
        var app = new App();
        Logger kept = app.Log;
        Assert.Equal(2, app.Run(PlatformOf(app, log: platform), ["--bad"]));
        kept.Info("later");
        Assert.True(platform.Lines.Count == 2 && platform.Lines[1] == "Info later", string.Join('|', platform.Lines));

        app = new App(own);
        app.Run(PlatformOf(app, log: platform), ["--bad"]);
        Assert.Equal("2 1", $"{platform.Lines.Count} {own.Lines.Count}");
    }

    [Test]
    public void AWindowFactoryAloneIsEnough()
    {
        var app = new App();
        app.On = name => _ = name == "frame" && Quit(app);
        Assert.Equal(0, app.Run(_ => app.Fake, []));
        Assert.Equal("custom  save", $"{app.Platform.Name} {app.Platform.DataDirectory} {app.Launch.SaveDirectory}");
        Assert.True(app.Platform.CreateAudio is null && app.Platform.Assets.FileExists("RedStrata.App.Tests.dll"));

        static bool Quit(App app)
        {
            app.Quit();
            return true;
        }
    }
}
