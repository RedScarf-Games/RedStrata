using System;
using System.Collections.Generic;
using System.Linq;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.IO;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Render.GL;
using RedStrata.Testing;

namespace RedStrata.App.Tests;

/// <summary>Games that are not ready after <see cref="GameApp.OnLoad"/>.</summary>
public sealed class LoadingTests
{
    private sealed class NoLog : ILogSink
    {
        public void Write(LogLevel level, string category, string message, Exception? error)
        {
        }
    }

    private sealed class App : GameApp
    {
        private readonly int _loadingCalls;
        private int _asked;

        /// <param name="loadingCalls">The game is ready at this call of <see cref="OnLoading"/>.</param>
        /// <param name="settings">Null: one step per frame.</param>
        public App(int loadingCalls, GameSettings? settings = null)
            : base((settings ?? new GameSettings { StepsPerSecond = 8 }) with { Title = "Loading test", LogDirectory = "", LogSink = new NoLog() })
        {
            _loadingCalls = loadingCalls;
            CreateGraphics = _ => null;
        }

        public FakeWindow Fake { get; } = new() { PumpTime = 0.125 };

        public List<string> Calls { get; } = new();

        public string Shown { get; private set; } = "";

        /// <summary>Runs in every callback, with its name.</summary>
        public Action<string>? On { get; set; }

        public new InputMap Input => base.Input;

        public new void Quit() => base.Quit();

        public new void Fail(string message) => base.Fail(message);

        /// <summary>Runs the game. Returns the callbacks, the exit code and the message to the player.</summary>
        public string Play(params string[] args)
        {
            int code = Run(new GamePlatform
            {
                Name = "test",
                CreateWindow = _ => Fake,
                Assets = new ReadOnlyFolder(AppContext.BaseDirectory),
                ShowError = (_, text) => Shown = text,
            }, args);
            return $"{string.Join(' ', Calls)} {code} {Shown}".TrimEnd();
        }

        protected override void OnLoad() => Note("load");

        protected override bool OnLoading(double dt)
        {
            Note("loading");
            return ++_asked >= _loadingCalls;
        }

        protected override void OnDrawLoading() => Note("picture");

        protected override void OnFrame(double dt) => Note("frame");

        protected override void OnStep(double dt) => Note("step");

        protected override void OnDraw() => Note("draw");

        protected override void OnSuspend() => Note("suspend");

        protected override void OnResume() => Note("resume");

        protected override void OnMemoryLow(bool critical) => Note("memory");

        protected override void OnGraphicsReset() => Note("reset");

        protected override void OnExit() => Note("exit");

        private void Note(string name)
        {
            Calls.Add(name);
            On?.Invoke(name);
        }
    }

    [Test]
    public void TheGameBeginsWhenItIsReady()
    {
        var app = new App(3);
        app.On = name =>
        {
            Assert.False(name == "picture" && (app.Input.MouseCaptured || app.Input.MenuOpen));
            if (name != "draw") return;
            Assert.True(app.Input.MouseCaptured); // Without a click.
            app.Quit();
        };
        Assert.Equal("load loading loading picture loading frame step draw exit 0", app.Play());
    }

    [Test]
    public void AGameThatIsReadyAtOnceSeesNoLoading()
    {
        var app = new App(1);
        app.On = name =>
        {
            if (name == "draw") app.Quit();
        };
        Assert.Equal("load loading frame step draw exit 0", app.Play());
        Assert.Equal("capture", app.Fake.Calls[0]);
        Assert.Equal(1, app.Fake.Pumps);

        app = new App(5);
        app.On = _ => app.Quit(); // In OnLoad.
        Assert.Equal("load exit 0", app.Play());
    }

    [Test]
    public void SettingUpDoesNotCountAsTimeOfTheGame()
    {
        var app = new App(2);
        app.On = name =>
        {
            if (name == "loading") app.Fake.TimeSeconds += 5;
            if (name == "draw" && app.Calls.Count(c => c == "draw") == 2) app.Quit();
        };
        Assert.True(app.Play().EndsWith("loading frame step draw frame step draw exit 0", StringComparison.Ordinal), string.Join(' ', app.Calls));
    }

    [Test]
    public void ThePlayerCanLeave()
    {
        foreach (bool escapeQuits in new[] { true, false })
        {
            var app = new App(99, new GameSettings { EscapeQuits = escapeQuits });
            app.On = name =>
            {
                if (name == "picture") app.Fake.Tap(Key.Escape);
            };
            Assert.Equal("load loading loading picture loading picture 0", app.Play());
        }

        var closed = new App(99);
        closed.Fake.CloseAtNextPump = true;
        Assert.Equal("load loading loading picture 0", closed.Play());
    }

    [Test]
    public void EscapeIsAnOrdinaryKeyAgainAfterwards()
    {
        var app = new App(3, new GameSettings { EscapeQuits = false, StepsPerSecond = 0 });
        int frames = 0;
        app.On = name =>
        {
            if (name != "frame") return;
            if (++frames == 1) app.Fake.Tap(Key.Escape);
            if (frames == 4) app.Quit();
        };
        app.Play();
        Assert.Equal(4, frames);
    }

    [Test]
    public void AMenuOfTheGameOutlivesTheLoading()
    {
        var app = new App(2);
        app.On = name =>
        {
            if (name == "load") app.Input.MenuOpen = true;
            if (name != "draw") return;
            Assert.True(app.Input.MenuOpen && !app.Input.MouseCaptured);
            app.Quit();
        };
        Assert.True(app.Play().EndsWith("draw exit 0", StringComparison.Ordinal));
    }

    [Test]
    public void AFailureIsAMessage()
    {
        var app = new App(99);
        app.On = name =>
        {
            if (app.Calls.Count(c => c == "loading") != 3 || name != "loading") return;
            app.Fail("The server is full.");
            app.Fail("Something else.");
            app.Quit();
        };
        Assert.Equal("load loading loading picture loading picture 1 The server is full.", app.Play());

        app = new App(99);
        app.On = name =>
        {
            if (name == "picture") throw new InvalidOperationException("It broke.");
        };
        Assert.Equal("load loading loading picture 1 The game could not start.\n\nIt broke.", app.Play());
    }

    [Test]
    public void AFailureIsAMessageAlsoIfTheGameSaysThatItIsReady()
    {
        foreach (int call in new[] { 1, 3 })
        {
            var app = new App(call);
            app.On = name =>
            {
                if (name != "loading" || app.Calls.Count(c => c == "loading") != call) return;
                app.Fail("The server is full.");
                app.Quit();
            };
            Assert.Equal(call == 1 ? "load loading 1 The server is full." : "load loading loading picture loading picture 1 The server is full.", app.Play());
        }

        // Without Quit the game goes on.
        var on = new App(2);
        on.On = name =>
        {
            if (name == "loading") on.Fail("No music.");
            if (name == "draw") on.Quit();
        };
        Assert.Equal("load loading loading frame step draw exit 1", on.Play());
    }

    [Test]
    public void ARunWithoutAPlayerThatNeverGetsReadyFails()
    {
        string calls = new App(99).Play("--seconds", "1");
        Assert.True(calls.EndsWith("loading picture 1", StringComparison.Ordinal), calls);
        Assert.True(new App(3).Play("--seconds", "1").EndsWith("exit 0", StringComparison.Ordinal));
    }

    [Test]
    public void TheSystemMayInterruptTheLoading()
    {
        var app = new App(4, new GameSettings { StepsPerSecond = 0 });
        int pictures = 0;
        app.On = name =>
        {
            if (name == "picture" && ++pictures == 1)
            {
                app.Fake.System(w =>
                {
                    w.Suspending();
                    w.GraphicsReset();
                    w.Resumed();
                    w.MemoryLow(true);
                });
            }
            else if (name == "draw" && app.Fake.Pumps == 3)
            {
                app.Fake.System(w =>
                {
                    w.Suspending();
                    w.Resumed();
                    w.GraphicsReset();
                });
            }
            else if (name == "draw")
            {
                app.Quit();
            }
        };

        // Only what the game must know later comes later.
        Assert.Equal("load loading loading picture loading picture loading reset frame draw suspend resume reset frame draw exit 0", app.Play());
    }

    [Test]
    public void AResumeAloneIsNotReported()
    {
        // The computer went to sleep while the game was loading and wakes up when it is ready.
        var app = new App(3, new GameSettings { StepsPerSecond = 0 });
        app.On = name =>
        {
            if (name == "picture") app.Fake.System(w => w.Suspending());
            if (name == "draw" && app.Fake.Pumps == 3) app.Quit();
            else if (name == "draw") app.Fake.System(w => w.Resumed());
        };
        Assert.Equal("load loading loading picture loading frame draw frame draw exit 0", app.Play());
    }

    private sealed class PictureApp() : GameApp(new GameSettings { Title = "RedStrata loading", Width = 200, Height = 100, LogDirectory = "", LogSink = new NoLog() })
    {
        public int Bright;

        protected override bool OnLoading(double dt)
        {
            LoadingText = "Joining";
            return Elapsed > 0.2;
        }

        protected override void OnFrame(double dt) => Quit();

        protected override void OnDrawLoading()
        {
            base.OnDrawLoading();
            byte[] pixels = Screenshot.ReadRgba(Window);
            int bright = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                Assert.True(pixels[i] >= 10); // The whole window is covered.
                bright += pixels[i] > 150 ? 1 : 0;
            }

            Bright = Math.Max(Bright, bright);
        }
    }

    [Test(Category = "gl")]
    public void TheTextIsOnTheScreen()
    {
        var app = new PictureApp();
        Assert.Equal(0, app.Run(Win32Platform.Create("redstrata-tests"), ["--seconds", "20"]));
        Assert.InRange(app.Bright, 50, 2000);
    }
}
