using System;
using RedStrata.Core.IO;
using RedStrata.Platform;
using RedStrata.Testing;

namespace RedStrata.App.Tests;

/// <summary>What a <see cref="GameApp"/> does for a slow or hot device.</summary>
public sealed class DeviceCareTests
{
    private const double Dt = 1.0 / 32;

    /// <summary>A phone: a window with fingers that the system can suspend.</summary>
    private sealed class Phone : FakeWindow, ITouchWindow
    {
        public ReadOnlySpan<TouchPoint> Touches => default;

        public float Density => 1;

        public SafeInsets SafeArea => default;

        public float KeyboardInset => 0;

        public bool TextInputActive { get; set; }

        public void ClaimTouch(int id)
        {
        }
    }

    private sealed class App : GameApp
    {
        private readonly FakeWindow _window;

        public App(FakeWindow window, bool spare = true)
            : base(new GameSettings { Title = "Test", StepsPerSecond = 0, LogDirectory = "", SpareDevice = spare })
        {
            CreateGraphics = _ => null;
            _window = window;
            _window.PumpTime = Dt;
            Assert.True(Start(new GamePlatform { Name = "test", CreateWindow = _ => _window, Assets = new ReadOnlyFolder(AppContext.BaseDirectory) }, new LaunchOptions { SaveDirectory = "save" }));
        }

        public new ViewGovernor? Governor
        {
            get => base.Governor;
            set => base.Governor = value;
        }

        /// <summary>Seconds that the game works in a frame. They pass within the frame.</summary>
        public double Work { get; set; }

        protected override void OnFrame(double dt) => _window.TimeSeconds += Work;

        protected override void OnMemoryLow(bool critical) => RadiusAtMemoryLow = Governor?.Radius ?? 0;

        public int RadiusAtMemoryLow { get; private set; }

        /// <summary>Frames of <see cref="Dt"/>, of which the game works for a part.</summary>
        public void Run(double seconds, double work = 0)
        {
            Work = work;
            _window.PumpTime = Dt - work;
            for (int i = 0; i < (int)Math.Round(seconds / Dt); i++)
            {
                Assert.True(RunFrame());
            }
        }
    }

    [Test]
    public void TheGovernorSeesLessFarOnASlowPhoneOnly()
    {
        var app = new App(new Phone()) { Governor = new ViewGovernor(3, 6) };
        app.Run(20, work: Dt * 0.9);
        Assert.Equal(6, app.Governor!.Radius); // Within the 1/30 s that the governor allows.

        // The game itself is quick, but the frames come late.
        app.Governor = new ViewGovernor(3, 6, 60);
        app.Run(5);
        Assert.Equal(5, app.Governor.Radius);
        app.Governor = null;
        app.Run(1);
        app.Finish();

        app = new App(new FakeWindow()) { Governor = new ViewGovernor(3, 6, 60) };
        app.Run(20);
        Assert.Equal(6, app.Governor.Radius);
        app.Finish();
    }

    [Test]
    public void WorkCountsWhenTheFrameIsInTime()
    {
        // 30 of 32 frames per second are in time. Without work there is spare time, so the radius comes back.
        var app = new App(new Phone()) { Governor = new ViewGovernor(3, 6) };
        app.Governor.StepDown();
        app.Run(32, work: Dt * 0.95);
        Assert.Equal(5, app.Governor.Radius);
        app.Run(32, work: Dt * 0.2);
        Assert.Equal(6, app.Governor.Radius);
        app.Finish();
    }

    [Test]
    public void AHotPhoneDrawsFewerFramesAlsoWithoutAGovernor()
    {
        var phone = new Phone();
        var app = new App(phone);
        app.Run(1);
        Assert.Equal(0, phone.MaxFrameRate);
        phone.Thermal = ThermalLevel.Severe;
        app.Run(1);
        Assert.Equal(24, phone.MaxFrameRate);
        phone.Thermal = ThermalLevel.Moderate;
        app.Run(1);
        Assert.Equal(0, phone.MaxFrameRate);

        phone.MaxFrameRate = 40;
        phone.Thermal = ThermalLevel.Severe;
        app.Run(1);
        Assert.Equal(24, phone.MaxFrameRate);
        phone.Thermal = ThermalLevel.None;
        app.Run(1);
        Assert.Equal(40, phone.MaxFrameRate); // The limit of the game is back.

        phone.MaxFrameRate = 20;
        phone.Thermal = ThermalLevel.Severe;
        app.Run(1);
        Assert.Equal(20, phone.MaxFrameRate);
        phone.MaxFrameRate = 50; // The game decides in the heat, and that stays.
        app.Run(1);
        phone.Thermal = ThermalLevel.None;
        app.Run(1);
        Assert.Equal(50, phone.MaxFrameRate);
        app.Finish();

        var desktop = new FakeWindow { Thermal = ThermalLevel.Severe };
        app = new App(desktop);
        app.Run(1);
        Assert.Equal(0, desktop.MaxFrameRate);
        app.Finish();
    }

    [Test]
    public void AFrameLimitIsNotASlowPhone()
    {
        // A display of 60 Hz shows 20 frames per second when 24 are allowed.
        var phone = new Phone { MaxFrameRate = 24 };
        var app = new App(phone) { Governor = new ViewGovernor(3, 6, 60) };
        phone.PumpTime = 0.05;
        for (int i = 0; i < 200; i++)
        {
            Assert.True(app.RunFrame());
        }

        Assert.Equal(6, app.Governor.Radius);
        app.Finish();
    }

    [Test]
    public void ShortMemoryIsAStepDownBeforeTheGameHears()
    {
        var phone = new Phone();
        var app = new App(phone) { Governor = new ViewGovernor(3, 6) };
        phone.System(w => w.MemoryLow(false));
        app.Run(Dt);
        Assert.Equal(5, app.RadiusAtMemoryLow);
        app.Finish();
    }

    [Test]
    public void ASettingSwitchesAllOfItOff()
    {
        var phone = new Phone { Thermal = ThermalLevel.Severe };
        var app = new App(phone, spare: false) { Governor = new ViewGovernor(3, 6, 60) };
        phone.System(w => w.MemoryLow(true));
        app.Run(20);
        Assert.Equal((0, 6), (phone.MaxFrameRate, app.Governor.Radius));
        app.Finish();
    }
}
