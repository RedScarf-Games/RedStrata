using System;
using System.Collections.Generic;
using RedStrata.Platform;
using RedStrata.Render.GL;
using RedStrata.Render.GL.Tests;
using RedStrata.Testing;

namespace RedStrata.UI.Tests;

public sealed class WindowInputTests
{
    private sealed class Window : IGameWindow
    {
        public HashSet<Key> Down { get; } = new();

        public HashSet<Key> Hit { get; } = new();

        public bool MouseDown { get; set; }

        public bool MouseHit { get; set; }

        public bool RightHit { get; set; }

        public string Typed { get; set; } = "";

        public int Width => 1280;

        public int Height => 720;

        public bool CloseRequested => false;

        public bool Focused { get; set; } = true;

        public bool MouseCaptured { get; set; }

        public (double X, double Y) MouseDelta => default;

        public (double X, double Y) MousePosition { get; set; } = (50, 20);

        public double WheelDelta { get; set; }

        public double TimeSeconds => 0;

        /// <summary>Forgets the edges, as a pump does.</summary>
        public void PumpEvents()
        {
            Hit.Clear();
            MouseHit = RightHit = false;
            Typed = "";
            WheelDelta = 0;
        }

        public void SwapBuffers()
        {
        }

        public void SetTitle(string title)
        {
        }

        public bool IsKeyDown(Key key) => Down.Contains(key);

        public bool WasKeyPressed(Key key) => Hit.Contains(key);

        public bool IsMouseDown(MouseButton button) => button == MouseButton.Left && MouseDown;

        public bool WasMousePressed(MouseButton button) => button switch
        {
            MouseButton.Left => MouseHit,
            MouseButton.Right => RightHit,
            _ => false,
        };

        public int ReadTypedChars(Span<char> output)
        {
            Typed.CopyTo(output);
            return Typed.Length;
        }

        public IntPtr GetProcAddress(string name) => 0;

        public void Dispose()
        {
        }
    }

    private sealed class Rig
    {
        private readonly HudRenderer _hud = new(FakeGl.Create());
        private string _text = "";

        public Rig(string? clipboard = null) => Ui = new UiContext(_hud, clipboard: new FakeClipboard { Text = clipboard });

        public Window Window { get; } = new();

        public UiContext Ui { get; }

        public string Text => _text;

        public int Clicks { get; private set; }

        public double Value { get; private set; }

        /// <summary>One frame with what the window has now; its edges end with it.</summary>
        public void Frame(double dt = 0.01)
        {
            Ui.BeginFrame(Window, dt);
            _hud.Begin(1280, 720);
            Clicks += Ui.Button("b", "B", 0, 0, 100, 40) ? 1 : 0;
            Clicks += Ui.RightClicked(0, 0, 100, 40) ? 100 : 0;
            Ui.TextField("t", ref _text, 100, 0, 50, 100);
            double value = Value;
            Ui.Slider("s", "", ref value, 0, 1, 0, 100, 100);
            Value = value;
            Ui.EndFrame();
            _hud.End();
            Window.PumpEvents();
        }

        public void Press()
        {
            Window.MouseDown = Window.MouseHit = true;
            Frame();
        }

        public void Release()
        {
            Window.MouseDown = false;
            Frame();
        }
    }

    [Test]
    public void TheClickThatBringsTheFocusIsIgnored()
    {
        var r = new Rig();
        r.Press();
        r.Release();
        Assert.Equal(1, r.Clicks);
        r.Window.Focused = false;
        r.Press();
        r.Release();
        r.Window.RightHit = true;
        r.Frame();
        Assert.Equal(1, r.Clicks);
        Assert.True(r.Ui.Pointer.X < 0);

        r.Window.Focused = r.Window.RightHit = true;
        r.Press();
        r.Window.MousePosition = (50, 100 + 25); // Dragging it over a slider does nothing either.
        r.Frame();
        Assert.Equal((1, 0.0), (r.Clicks, r.Value));
        r.Window.MousePosition = (50, 20);
        r.Release();
        r.Press();
        Assert.Equal(2, r.Clicks);

        // The window can report the press while it still has no focus, and up and down again within one pump.
        r.Release();
        r.Window.Focused = false;
        r.Press();
        r.Window.Focused = true;
        r.Frame();
        Assert.Equal(2, r.Clicks);
        r.Press();
        Assert.Equal(3, r.Clicks);
    }

    [Test]
    public void ACapturedMouseIsNoPointer()
    {
        var r = new Rig();
        r.Window.MouseCaptured = true;
        r.Press();
        Assert.Equal(0, r.Clicks);
        Assert.True(r.Ui.Pointer.X < 0);
        r.Window.MouseCaptured = false;
        r.Frame();
        Assert.Equal((50f, 20f), r.Ui.Pointer);
        Assert.Equal(0, r.Clicks);
    }

    [Test]
    public void KeysReachATextField()
    {
        var r = new Rig("Ёж");
        r.Window.MousePosition = (90, 60);
        r.Press();
        r.Release();
        r.Window.Typed = "Привет, ";
        r.Frame();
        r.Window.Down.Add(Key.LeftControl);
        r.Window.Hit.Add(Key.V);
        r.Frame();
        Assert.Equal("Привет, Ёж", r.Text);
        r.Window.Down.Add(Key.RightAlt); // AltGr+V.
        r.Window.Hit.Add(Key.V);
        r.Frame();
        Assert.Equal("Привет, Ёж", r.Text);
        r.Window.Down.Clear();
        r.Window.Hit.Add(Key.Home);
        r.Frame();

        // Delete repeats after 0.4 s, every 0.04 s.
        r.Window.Hit.Add(Key.Delete);
        r.Window.Down.Add(Key.Delete);
        r.Frame();
        Assert.Equal("ривет, Ёж", r.Text);
        r.Frame(0.3);
        Assert.Equal("ривет, Ёж", r.Text);
        r.Frame(0.11);
        Assert.Equal("ивет, Ёж", r.Text);
        r.Frame(0.05);
        Assert.Equal("вет, Ёж", r.Text);
        r.Window.Down.Clear();
        r.Frame(1);
        Assert.Equal("вет, Ёж", r.Text);
        r.Window.Hit.Add(Key.Escape);
        r.Frame();
        Assert.False(r.Ui.IsTyping || r.Ui.BackPressed);
        r.Window.Hit.Add(Key.Escape);
        r.Frame();
        Assert.True(r.Ui.BackPressed);
        r.Window.Down.Add(Key.RightShift);
        r.Window.WheelDelta = -2;
        r.Frame();
        Assert.True(r.Ui.Shift);
        Assert.Equal(-2f, r.Ui.Wheel);
        r.Window.Focused = false;
        r.Window.WheelDelta = 1;
        r.Window.Hit.Add(Key.Escape);
        r.Frame();
        Assert.False(r.Ui.Shift || r.Ui.BackPressed || r.Ui.Wheel != 0);
    }

    [Test]
    public void BothEnterKeysLeaveAFieldAlone()
    {
        foreach (Key key in new[] { Key.Enter, Key.NumpadEnter })
        {
            var r = new Rig();
            r.Window.MousePosition = (90, 60);
            r.Press();
            r.Release();
            r.Window.Typed = "a\r";
            r.Window.Hit.Add(key);
            r.Frame();
            Assert.Equal(("a", true), (r.Text, r.Ui.IsTyping), key.ToString());
        }
    }

    [Test]
    public void AMenuWithTheSameLabelsAllocatesNothing()
    {
        using NoGcScope scope = NoGcScope.Enter();
        var hud = new HudRenderer(FakeGl.Create());
        FakeGl.Recording = false;
        var ui = new UiContext(hud);
        var screens = new ScreenStack();
        screens.Push(new Menu());
        screens.Push(new Menu());
        var window = new Window { MouseDown = true };
        void Frames(int count)
        {
            for (int i = 0; i < count; i++)
            {
                window.MousePosition = (i % 400, i % 300);
                window.MouseHit = i % 7 == 0;
                ui.BeginFrame(window, 0.01);
                screens.Update(ui, 0.01);
                hud.Begin(1280, 720);
                screens.Draw(ui);
                ui.EndFrame();
                hud.End();
            }
        }

        Frames(1000);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Frames(1000);
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private sealed class Menu : IScreen
    {
        private string _name = "Мир";
        private double _volume = 0.5;
        private double _view = 0.5;

        public bool PausesGame => true;

        public void Update(UiContext ui, double dt)
        {
        }

        public void Draw(UiContext ui)
        {
            ui.Shade();
            ui.Panel(0, 0, 400, 400);
            ui.TextCentered("Меню", 200, 10, 32, bold: true);
            for (int i = 0; i < 4; i++)
            {
                ui.Button(new UiId("row", i), "Продолжить", 10, 50 + (i * 45), 200, 40, primary: i == 0);
            }

            ui.Slider("volume", "Громкость", ref _volume, 0, 1, 10, 240, 300);
            ui.Slider("view", "Обзор", ref _view, 0, 1, 10, 280, 300, "64 м");
            ui.TextField("name", ref _name, 20, 10, 300, 200, "Имя");
            ui.TextWrapped("Несколько слов, которые не помещаются в одну строку.", 10, 340, 150);
            ui.Clip(0, 0, 50, 50);
            ui.NineSlice(2, 0, 0, 100, 100, 8);
            ui.Unclip();
            ui.Tooltip("Подсказка");
        }
    }
}
