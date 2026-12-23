using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Assets.Images;
using RedStrata.Core.Diagnostics;
using RedStrata.Platform;
using RedStrata.Testing;

namespace RedStrata.App.Tests;

public sealed class GameAppTests
{
    private sealed class Item(string name, List<string> calls, bool fails = false) : IDisposable
    {
        public void Dispose()
        {
            calls.Add(name);
            if (fails)
            {
                throw new InvalidOperationException(name);
            }
        }
    }

    private sealed class ListSink(List<string> lines) : ILogSink
    {
        public bool Fails { get; set; }

        public void Write(LogLevel level, string category, string message, Exception? error)
        {
            if (Fails)
            {
                throw new IOException("sink");
            }

            lines.Add($"{level} {category}: {message} {error?.Message}".TrimEnd());
        }
    }

    /// <summary>Without graphics. Hooks run in the callback of the same name.</summary>
    private sealed class TestApp : GameApp
    {
        private TestApp(ListSink sink, List<string> lines, GameSettings settings) : base(settings with { LogSink = sink, LogDirectory = "" })
        {
            Sink = sink;
            Lines = lines;
            CreateGraphics = _ => null;
            FakeWindow.Calls = Calls;
            Own(new Item("constructor", Calls));
        }

        public static TestApp Create(GameSettings? settings = null)
        {
            var lines = new List<string>();
            return new TestApp(new ListSink(lines), lines, settings ?? new GameSettings { Title = "Test" });
        }

        public FakeWindow FakeWindow { get; } = new() { PumpTime = 0.125 };

        public List<string> Calls { get; } = new();

        public ListSink Sink { get; }

        public List<string> Lines { get; }

        public GameWindowOptions? Options { get; private set; }

        public Action<TestApp>? Load, Frame, Step, Draw, Exit;

        public string Log2 => string.Join(" | ", Lines);

        public new double Elapsed => base.Elapsed;

        public new long FrameCount => base.FrameCount;

        public new bool Unattended => base.Unattended;

        public new LaunchOptions Launch => base.Launch;

        public new IGameWindow Window => base.Window;

        public new InputMap Input => base.Input;

        public int Start(params string[] args) => Run(o =>
        {
            Options = o;
            return FakeWindow;
        }, args);

        public new void Quit() => base.Quit();

        public new void Fail(string message) => base.Fail(message);

        public new void RequestScreenshot(string path) => base.RequestScreenshot(path);

        public new void Release(IDisposable item) => base.Release(item);

        public Item Add(string name, bool fails = false) => Own(new Item(name, Calls, fails));

        public object TouchRenderer() => Renderer;

        protected override void OnLoad() => Load?.Invoke(this);

        protected override void OnFrame(double dt) => Frame?.Invoke(this);

        protected override void OnStep(double dt) => Step?.Invoke(this);

        protected override void OnDraw() => Draw?.Invoke(this);

        protected override void OnExit()
        {
            Calls.Add("exit");
            Exit?.Invoke(this);
        }
    }

    private static string TempFile(string name) => Path.Combine(Path.GetTempPath(), "rs-app-" + Guid.NewGuid().ToString("N"), name);

    private static void DeleteDirectoryOf(string file)
    {
        if (Directory.Exists(Path.GetDirectoryName(file)))
        {
            Directory.Delete(Path.GetDirectoryName(file)!, true);
        }
    }

    [Test]
    public void ANormalRun()
    {
        var app = TestApp.Create(new GameSettings { Title = "Test", Width = 640, Height = 480, VSync = false });
        app.Load = a =>
        {
            Assert.Equal(0.0, a.Elapsed);
            a.FakeWindow.TimeSeconds += 50; // Loading does not count.
            a.Add("world");
            a.Add("view");
        };
        app.Exit = a =>
        {
            Assert.Near(2, a.Elapsed, 1e-6);
            Assert.Equal(16L, a.FrameCount);
            Assert.True(a.Unattended);
            Assert.Equal("dir", a.Launch.SaveDirectory);
        };
        Assert.Equal(0, app.Start("--seconds", "2", "--save", "dir"), app.Log2);
        app.Calls.RemoveAll(c => c == "swap");
        Assert.Equal("exit view world constructor window", string.Join(' ', app.Calls));
        Assert.Equal("Test 640 480 False", $"{app.Options!.Title} {app.Options.Width} {app.Options.Height} {app.Options.VSync}");
        Assert.Equal(0, app.Lines.Count);
        Assert.Throws<InvalidOperationException>(() => app.Start());
        Assert.Throws<InvalidOperationException>(() => _ = app.Window);
    }

    [Test]
    public void TheMouseIsFreeBeforeOnExit()
    {
        var app = TestApp.Create();
        app.Frame = a => a.Quit();
        Assert.Equal(0, app.Start());
        Assert.Equal("capture swap free exit constructor window", string.Join(' ', app.Calls));
    }

    [Test]
    public void QuitEndsAfterTheFrame()
    {
        foreach (string place in new[] { "frame", "step", "draw" })
        {
            var app = TestApp.Create();
            Action<TestApp> quit = a => a.Quit();
            app.Frame = place == "frame" ? quit : null;
            app.Step = place == "step" ? quit : null;
            app.Draw = place == "draw" ? quit : null;
            Assert.Equal(0, app.Start());
            Assert.Equal("1 1", $"{app.FrameCount} {app.FakeWindow.Swaps}", place);
        }

        var early = TestApp.Create();
        early.Load = a => a.Quit();
        Assert.Equal(0, early.Start());
        Assert.Equal("0 0 exit constructor window", $"{early.FrameCount} {early.FakeWindow.Pumps} {string.Join(' ', early.Calls)}");
    }

    [Test]
    public void AnExceptionStillReleasesEverythingInReverse()
    {
        foreach (string place in new[] { "load", "frame", "step", "draw", "exit" })
        {
            var app = TestApp.Create();
            Action<TestApp> fail = _ => throw new InvalidOperationException("boom");
            app.Load = a =>
            {
                a.Add("first");
                a.Add("second", fails: true);
                if (place == "load")
                {
                    fail(a);
                }
            };
            app.Frame = place == "frame" ? fail : null;
            app.Step = place == "step" ? fail : null;
            app.Draw = place == "draw" ? fail : null;
            app.Exit = place == "exit" ? fail : null;
            app.FakeWindow.CloseAtNextPump = true;
            Assert.Equal(1, app.Start(), place);
            app.Calls.RemoveAll(c => c is "swap" or "capture" or "free");
            Assert.Equal((place == "exit" ? "exit " : "") + "second first constructor window", string.Join(' ', app.Calls), place);
            Assert.True(app.Log2.Contains("boom", StringComparison.Ordinal) && app.Log2.Contains("second", StringComparison.Ordinal), app.Log2);
        }
    }

    [Test]
    public void ABrokenLogSinkDoesNotStopTheRelease()
    {
        var app = TestApp.Create();
        app.Sink.Fails = true;
        app.Frame = _ => throw new InvalidOperationException("boom");
        Assert.Equal(1, app.Start());
        Assert.True(app.FakeWindow.Disposed);
        Assert.True(app.Calls.Contains("constructor"));
    }

    [Test]
    public void FailGoesOnAndReturnsOne()
    {
        var app = TestApp.Create();
        app.Frame = a =>
        {
            if (a.FrameCount == 0)
            {
                a.Fail("not saved");
            }

            if (a.FrameCount == 3)
            {
                a.Quit();
            }
        };
        Assert.Equal(1, app.Start());
        Assert.Equal(4L, app.FrameCount);
        Assert.Equal("Error Test: not saved", app.Log2);
        Assert.True(app.Calls.Contains("exit"));
    }

    [Test]
    public void AFailureToCreateTheWindowIsReported()
    {
        var app = TestApp.Create();
        Assert.Equal(1, app.Run(_ => throw new PlatformNotSupportedException("no GL"), Array.Empty<string>()));
        Assert.True(app.Log2.Contains("no GL", StringComparison.Ordinal));
        Assert.Equal("constructor", string.Join(' ', app.Calls));

        // The renderers fail without real OpenGL. The window is released then too.
        app = TestApp.Create();
        app.CreateGraphics = AppGraphics.Create;
        Assert.Equal(1, app.Start());
        Assert.Equal("constructor window", string.Join(' ', app.Calls));
    }

    [Test]
    public void OnlyRunsWithoutAPlayerAreHidden()
    {
        // A picture alone does not hide the window: a player has to end that run.
        Assert.Equal("False True False False", $"{Hidden()} {Hidden("--seconds", "1")} {Hidden("--seconds", "1", "--show")} {Hidden("--screenshot", "x.png")}");

        static bool Hidden(params string[] args)
        {
            var app = TestApp.Create();
            app.Load = _ => throw new InvalidOperationException("The options are known, no run is needed.");
            app.Start(args);
            return app.Options!.Hidden;
        }
    }

    [Test]
    public void BadArgumentsReturnTwo()
    {
        Assert.Equal(2, TestApp.Create().Start("--screenshot", "x.gif"));
        var app = TestApp.Create();
        Assert.Equal(2, app.Start("--sound"));
        Assert.True(app.Options is null);
        Assert.True(app.Log2.Contains("'--sound'", StringComparison.Ordinal) && app.Log2.Contains("--save <dir>", StringComparison.Ordinal), app.Log2);
        Assert.Equal("constructor", string.Join(' ', app.Calls));
        Assert.Throws<InvalidOperationException>(() => app.Start());
    }

    [Test]
    public void ReleaseDisposesOnce()
    {
        var app = TestApp.Create();
        app.Load = a =>
        {
            Item world = a.Add("world");
            a.Add("view");
            a.Release(world);
            Assert.Throws<ArgumentException>(() => a.Release(world));
            Assert.Throws<InvalidOperationException>(() => a.TouchRenderer()); // This run has none.
            a.Quit();
        };
        Assert.Equal(0, app.Start());
        Assert.Equal("world exit view constructor window", string.Join(' ', app.Calls));
    }

    [Test]
    public void NothingIsAvailableBeforeTheRun()
    {
        var app = TestApp.Create();
        Assert.Throws<InvalidOperationException>(() => _ = app.Window);
        Assert.Throws<InvalidOperationException>(() => _ = app.Launch);
        Assert.Throws<InvalidOperationException>(app.Quit);
        Assert.Throws<ArgumentException>(() => app.RequestScreenshot("x.jpg"));
        Assert.True(app.Input.CaptureMouse);
        Assert.Equal("0 0", $"{app.FrameCount} {app.Elapsed}");
    }

    [Test]
    public void ScreenshotsAreWrittenBeforeTheSwap()
    {
        string asked = TempFile("asked.png"), last = TempFile("last.bmp");
        try
        {
            var app = TestApp.Create();
            app.Frame = a =>
            {
                if (a.FrameCount == 1)
                {
                    a.RequestScreenshot(asked);
                }

                Assert.Equal(a.FrameCount >= 2, File.Exists(asked));
                Assert.False(File.Exists(last));
                if (a.FrameCount == 3)
                {
                    a.Quit();
                }
            };
            Assert.Equal(0, app.Start("--screenshot", last), app.Log2);
            byte[] pixels = Screenshot.ReadRgba(new FakeWindow());
            var bmp = new MemoryStream();
            Bmp.Write(bmp, 3, 2, pixels);
            RgbaImage png = Png.Decode(File.ReadAllBytes(asked));
            Assert.Equal("3 2", $"{png.Width} {png.Height}");
            Assert.SequenceEqual(pixels, png.Pixels);
            Assert.SequenceEqual(bmp.ToArray(), File.ReadAllBytes(last));
        }
        finally
        {
            DeleteDirectoryOf(asked);
            DeleteDirectoryOf(last);
        }
    }

    [Test]
    public void AScreenshotThatCannotBeWrittenIsAFailure()
    {
        string path = TempFile("x.bmp");
        try
        {
            var app = TestApp.Create();
            app.Load = a => a.FakeWindow.Width = 0; // Minimised to the end.
            Assert.Equal(1, app.Start("--seconds", "1", "--screenshot", path));
            Assert.True(app.Log2.Contains("minimised", StringComparison.Ordinal), app.Log2);
            Assert.True(app.Calls.Contains("exit"));
            Assert.False(File.Exists(path));

            app = TestApp.Create();
            app.FakeWindow.HasGl = false;
            Assert.Equal(1, app.Start("--seconds", "1", "--screenshot", path));
            Assert.True(app.Log2.Contains("glGetIntegerv", StringComparison.Ordinal), app.Log2);
            Assert.True(app.Calls.Contains("exit"));
        }
        finally
        {
            DeleteDirectoryOf(path);
        }
    }

    [Test]
    public void OneBadScreenshotDoesNotLoseTheOthers()
    {
        string blocked = TempFile("blocked.png"), good = TempFile("good.bmp"), late = TempFile("late.bmp");
        try
        {
            Directory.CreateDirectory(blocked); // A directory is in the way.
            var app = TestApp.Create();
            app.Frame = a =>
            {
                a.RequestScreenshot(blocked);
                a.RequestScreenshot(good);
                a.Quit();
            };
            app.Exit = a => a.RequestScreenshot(late); // Too late, no frame follows.
            Assert.Equal(1, app.Start());
            Assert.True(File.Exists(good));
            Assert.Equal(2, app.Lines.Count);
            Assert.True(app.Lines[0].Contains(blocked, StringComparison.Ordinal) && app.Lines[1].Contains(late, StringComparison.Ordinal), app.Log2);
        }
        finally
        {
            DeleteDirectoryOf(blocked);
            DeleteDirectoryOf(good);
        }
    }

    [Test]
    public void SettingsAreChecked()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new GameSettings { Width = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new GameSettings { Height = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new GameSettings { StepsPerSecond = -1 });
        Assert.Throws<ArgumentException>(() => new GameSettings { SaveDirectory = " " });
        Assert.Throws<ArgumentException>(() => _ = new GameSettings() with { SaveDirectory = "" });
        var d = new GameSettings();
        Assert.Equal("RedStrata 1280 720 True save 60 True", $"{d.Title} {d.Width} {d.Height} {d.VSync} {d.SaveDirectory} {d.StepsPerSecond} {d.EscapeQuits}");
        Assert.Null(d.LogSink);
    }
}
