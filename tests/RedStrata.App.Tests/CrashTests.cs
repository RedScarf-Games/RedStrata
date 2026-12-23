using System;
using System.IO;
using System.Linq;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.IO;
using RedStrata.Platform;
using RedStrata.Testing;

namespace RedStrata.App.Tests;

/// <summary>What stays behind when a game fails: log file, report and message.</summary>
public sealed class CrashTests : IDisposable
{
    private sealed class App(string logs = "logs", ILogSink? sink = null)
        : GameApp(new GameSettings { Title = "Crash test", StepsPerSecond = 0, LogDirectory = logs, LogSink = sink })
    {
        public Action<App>? Load, Frame, Suspend, Exit;

        public new Logger Log => base.Log;

        public new void Quit() => base.Quit();

        public new void Fail(string message) => base.Fail(message);

        protected override void OnLoad() => Load?.Invoke(this);

        protected override void OnFrame(double dt) => Frame?.Invoke(this);

        protected override void OnSuspend() => Suspend?.Invoke(this);

        protected override void OnExit() => Exit?.Invoke(this);
    }

    private sealed class NoSink : ILogSink
    {
        public void Write(LogLevel level, string category, string message, Exception? error)
        {
        }
    }

    private readonly string _data = Path.Combine(Path.GetTempPath(), "rs-app-" + Guid.NewGuid().ToString("N"));
    private readonly FakeWindow _window = new() { PumpTime = 0.125 };
    private string _shown = "";
    private bool _windowGone;

    public void Dispose()
    {
        if (Directory.Exists(_data))
        {
            Directory.Delete(_data, true);
        }
    }

    private int Run(App app, params string[] args)
    {
        app.CreateGraphics = _ => null;
        return app.Run(new GamePlatform
        {
            Name = "test",
            CreateWindow = _ => _window,
            Assets = new ReadOnlyFolder(AppContext.BaseDirectory),
            DataDirectory = _data,
            DeviceInfo = "Test device",
            Log = new NoSink(),
            ShowError = (title, text) =>
            {
                _shown += $"[{title}] {text}";
                _windowGone = _window.Disposed;
            },
        }, args);
    }

    private string[] Reports() => Directory.Exists(Path.Combine(_data, "logs")) ? Directory.GetFiles(Path.Combine(_data, "logs"), "crash-*.txt") : [];

    private static void Break(App app) => throw new InvalidOperationException("It broke.");

    [Test]
    public void ACrashLeavesALogAReportAndAMessage()
    {
        var app = new App { Load = a => a.Log.Info("A line before."), Frame = Break };
        Assert.Equal(1, Run(app));
        string log = File.ReadAllText(Path.Combine(_data, "logs", "game.log"));
        Assert.True(log.Contains("A line before.", StringComparison.Ordinal) && log.Contains("It broke.", StringComparison.Ordinal), log);
        string report = File.ReadAllText(Reports().Single());
        foreach (string part in new[] { "Crash test", "Test device", "InvalidOperationException: It broke.", nameof(Break), "A line before." })
        {
            Assert.True(report.Contains(part, StringComparison.Ordinal), part);
        }

        Assert.Equal($"[Crash test] The game stopped because of an error.\n\nIt broke.\n\nDetails are in {Reports()[0]}", _shown);
        Assert.True(_windowGone, "the message must not be behind the window");
    }

    [Test]
    public void AFailedStartIsShownToo()
    {
        Assert.Equal(1, Run(new App { Load = Break }));
        Assert.True(_shown.StartsWith("[Crash test] The game could not start.\n\nIt broke.", StringComparison.Ordinal), _shown);
        Assert.Equal(1, Reports().Length);
    }

    [Test]
    public void AGameThatGivesUpBeforeTheFirstFrameSaysWhy()
    {
        var app = new App
        {
            Load = a =>
            {
                a.Fail("The content is missing.");
                a.Fail("Second.");
                a.Quit();
            },
        };
        Assert.Equal(1, Run(app));
        Assert.Equal("[Crash test] The content is missing.", _shown);
        Assert.Equal(0, Reports().Length);
    }

    [Test]
    public void FailuresDuringTheGameAreOnlyLogged()
    {
        var app = new App { Load = a => a.Fail("Early."), Frame = a => a.Quit(), Exit = a => a.Fail("Late.") };
        Assert.Equal(1, Run(app));
        Assert.Equal("", _shown);
    }

    [Test]
    public void AnUnattendedRunNeverAsksAnyone()
    {
        foreach (string[] args in new[] { new[] { "--seconds", "5" }, ["--seconds", "5", "--show"] })
        {
            Assert.Equal(1, Run(new App { Load = Break }, args));
            Assert.Equal(1, Run(new App { Frame = Break }, args));
        }

        Assert.Equal(2, Run(new App(), "--seconds"));
        Assert.Equal("", _shown);
        Assert.Equal(4, Reports().Length);
    }

    [Test]
    public void ALostGraphicsCardSavesFirst()
    {
        string calls = "";
        var app = new App { Suspend = _ => calls += "save ", Exit = _ => calls += "exit " };
        app.Frame = _ => _window.FailNextSwap = new GraphicsLostException("Device removed.");
        Assert.Equal(1, Run(app));
        Assert.Equal("save ", calls);
        Assert.True(_shown.Contains("The graphics card was reset.", StringComparison.Ordinal), _shown);
    }

    [Test]
    public void FilesAreOptional()
    {
        Assert.Equal(1, Run(new App(logs: "") { Frame = Break }));
        Assert.False(Directory.Exists(_data));
        Assert.Equal("[Crash test] The game stopped because of an error.\n\nIt broke.", _shown);

        // With an own sink only the report is written.
        Assert.Equal(1, Run(new App(sink: new NoSink()) { Frame = Break }));
        Assert.Equal(1, Directory.GetFiles(Path.Combine(_data, "logs")).Length);
        Assert.Equal(1, Reports().Length);
    }
}
