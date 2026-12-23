using System;
using System.Collections.Generic;
using System.Linq;
using RedStrata.Platform;
using RedStrata.Render.GL;
using RedStrata.Render.GL.Tests;
using RedStrata.Testing;

namespace RedStrata.UI.Tests;

public sealed class TouchTests
{
    /// <summary>Pixels per dp and per unit of the phone.</summary>
    private const float Dp = 2.625f, Unit = Dp * 0.75f;

    /// <summary>One frame per call; positions are units without a safe area.</summary>
    private sealed class Rig
    {
        private readonly HudRenderer _hud = new(FakeGl.Create());
        private readonly Action<UiContext> _draw;

        public Rig(Action<UiContext> draw)
        {
            _draw = draw;
            Ui = new UiContext(_hud);
        }

        public FakeTouchWindow Window { get; } = new();

        public UiContext Ui { get; }

        public List<FakeGl.Quad> Quads { get; private set; } = new();

        public void Frame(double dt = 0.01)
        {
            Ui.BeginFrame(Window, dt);
            Quads = FakeGl.Frame(_hud, Window.Width, Window.Height, () =>
            {
                _draw(Ui);
                Ui.EndFrame();
            });
            Window.PumpEvents();
        }

        public void Begin(float x, float y, int id = 1)
        {
            Window.Begin(id, x * Unit, y * Unit);
            Frame();
        }

        public void Move(float x, float y, int id = 1)
        {
            Window.Move(id, x * Unit, y * Unit);
            Frame();
        }

        public void End(int id = 1, bool cancelled = false)
        {
            Window.End(id, cancelled);
            Frame();
        }

        public void Tap(float x, float y)
        {
            Begin(x, y);
            End();
        }
    }

    [Test]
    public void AButtonFiresWhenTheFingerIsLifted()
    {
        int clicks = 0;
        bool hovered = false;
        var r = new Rig(ui =>
        {
            clicks += ui.Button("a", "A", 10, 10, 100, 64) ? 1 : 0;
            hovered = ui.IsHovered(10, 10, 100, 64);
        });
        r.Frame();
        Assert.True(r.Ui.Touch);
        Assert.False(hovered);
        r.Begin(50, 40);
        Assert.Equal((0, true), (clicks, hovered));
        r.Frame();
        r.End();
        Assert.Equal((1, true), (clicks, hovered));
        r.Frame();
        Assert.Equal((1, false), (clicks, hovered));
        r.Tap(200, 40);
        Assert.Equal(1, clicks);
    }

    [Test]
    public void ADragCancelsAButton()
    {
        int clicks = 0;
        var r = new Rig(ui => clicks += ui.Button("a", "A", 0, 0, 200, 200) ? 1 : 0);
        r.Begin(100, 100);
        r.Move(100, 100 + (7.5f * Dp / Unit));
        r.End();
        Assert.Equal(1, clicks);
        r.Begin(100, 100);
        r.Move(100 + (8.5f * Dp / Unit), 100);
        Assert.True(r.Ui.Pointer.X < 0);
        r.Move(100, 100); // Coming back does not help.
        r.End();
        Assert.Equal(1, clicks);

        // The movement can come with the lifting.
        r.Begin(100, 100);
        r.Window.Move(1, 150 * Unit, 100 * Unit);
        r.End();
        Assert.Equal(1, clicks);
    }

    [Test]
    public void AFingerThatRestsIsARightClick()
    {
        int clicks = 0, rights = 0;
        bool takes = true;
        var r = new Rig(ui =>
        {
            rights += takes && ui.RightClicked(0, 0, 100, 100) ? 1 : 0;
            clicks += ui.Interact("a", 0, 0, 100, 100, out _) ? 1 : 0;
        });
        r.Begin(50, 50);
        r.Frame(0.3);
        Assert.Equal((0, 0), (clicks, rights));
        r.Frame(0.1);
        Assert.Equal((0, 1), (clicks, rights));
        r.Frame(1);
        r.End();
        Assert.Equal((0, 1), (clicks, rights));
        r.Begin(50, 50); // A drag is none.
        r.Move(90, 50);
        r.Frame(1);
        r.End();
        Assert.Equal((0, 1), (clicks, rights));

        // Where nothing takes a right click, it stays a slow click.
        takes = false;
        r.Begin(50, 50);
        r.Frame(1);
        r.End();
        Assert.Equal((1, 1), (clicks, rights));
    }

    [Test]
    public void ASliderReactsAtOnce()
    {
        double value = 0;
        int clicks = 0;
        var r = new Rig(ui =>
        {
            ui.Slider("s", "", ref value, 0, 1, 0, 100, 200);
            clicks += ui.Interact("behind", 0, 0, 500, 500, out _) || ui.RightClicked(0, 0, 500, 500) ? 1 : 0;
        });
        r.Begin(50, 102); // Also above the track.
        Assert.Near(0.25, value, 1e-3);
        r.Move(52, 102); // Less than a drag.
        Assert.Near(0.26, value, 1e-3);
        r.Move(150, 300);
        Assert.Near(0.75, value, 1e-3);
        r.Frame(1);
        r.End();
        r.Frame();
        Assert.Equal(0, clicks);
        Assert.Near(0.75, value, 1e-3);
        r.Begin(20, 300);
        r.Move(50, 110); // It did not start there.
        r.End();
        Assert.Near(0.75, value, 1e-3);
    }

    [Test]
    public void AButtonAboveASliderKeepsTheFinger()
    {
        double value = 0;
        int clicks = 0;
        var r = new Rig(ui =>
        {
            clicks += ui.Button("b", "B", 0, 100, 100, 40) ? 1 : 0;
            ui.Slider("s", "", ref value, 0, 1, 0, 100, 200);
        });
        r.Tap(50, 120);
        Assert.Equal((1, 0.0), (clicks, value));
    }

    [Test]
    public void AFingerScrolls()
    {
        float offset = -1, content = 1000;
        int row = -1;
        double value = 0;
        var r = new Rig(ui =>
        {
            offset = ui.BeginScroll("list", 0, 100, 200, 300, content);
            for (int i = 0; i < 20; i++)
            {
                row = ui.Button(new UiId("row", i), "", 0, 100 + (i * 50) - offset, 150, 50) ? i : row;
            }

            ui.Slider("s", "", ref value, 0, 1, 150, 100 - offset, 40);
            ui.EndScroll();
        });
        r.Tap(50, 120);
        Assert.Equal((0, 0f), (row, offset));
        r.Begin(50, 300);
        r.Move(50, 200);
        r.Move(50, 150);
        Assert.Near(150, offset, 0.01);
        r.End();
        Assert.Equal(0, row);
        r.Frame();
        Assert.Near(150, offset, 0.01);
        r.Tap(50, 120); // 100 + 3 * 50 - 150 = 100.
        Assert.Equal(3, row);
        r.Tap(50, 420); // Row 9 is there, but not visible.
        Assert.Equal(3, row);

        r.Begin(50, 300);
        r.Move(50, -5000);
        Assert.Equal(700f, offset);
        r.Move(50, -4990); // It turns at once at the end.
        Assert.Near(690, offset, 0.01);
        r.End();
        content = 400;
        r.Frame();
        Assert.Equal(100f, offset);
        content = 200;
        r.Begin(50, 300);
        r.Move(50, 200);
        r.End();
        Assert.Equal(0f, offset);

        content = 1000;
        r.Begin(50, 50); // Starts outside.
        r.Move(50, 0);
        r.End();
        r.Begin(170, 120); // The slider keeps its finger.
        r.Move(170, 50);
        r.End();
        Assert.Equal(0f, offset);
        Assert.Near(0.5, value, 0.01);
    }

    [Test]
    public void TheWheelScrolls()
    {
        var r = new UiRig { At = (50, 150) };
        float a = 0, b = 0;
        bool both = true, throws = false;
        void Draw()
        {
            a = r.Ui.BeginScroll("a", 0, 100, 200, 100, 1000);
            r.Ui.Clip(0, 0, 100, 1000); // Cut to the area.
            r.Ui.Rect(0, 0, 500, 500, 0xff010203);
            r.Ui.Unclip();
            r.Ui.Rect(0, 0, 500, 500, 0xff010204);
            throws = Throws(() => r.Ui.BeginScroll("c", 0, 0, 1, 1, 1));
            r.Ui.EndScroll();
            if (both)
            {
                b = r.Ui.BeginScroll("b", 0, 300, 200, 100, 1000);
                r.Ui.EndScroll();
            }

            r.Ui.Rect(0, 0, 500, 500, 0xff010205);
        }

        r.Frame(Draw, new UiInput { Wheel = -1 });
        Assert.True(throws);
        Assert.Equal((60f, 0f), (a, b));
        FakeGl.Quad[] q = r.Quads.ToArray();
        Assert.Equal((0f, 100f, 100f, 100f), (q[0].X, q[0].Y, q[0].W, q[0].H));
        Assert.Equal((0f, 100f, 200f, 100f), (q[1].X, q[1].Y, q[1].W, q[1].H));
        Assert.Equal((0f, 0f, 500f, 500f), (q[^1].X, q[^1].Y, q[^1].W, q[^1].H));
        r.At = (50, 350);
        r.Frame(Draw, new UiInput { Wheel = -2 });
        Assert.Equal((60f, 120f), (a, b));
        r.Frame(Draw, new UiInput { Down = true, Pressed = true }); // A mouse does not drag the content.
        r.At = (50, 300);
        r.Frame(Draw, new UiInput { Down = true });
        Assert.Equal((60f, 120f), (a, b));
        both = false;
        r.Frame(Draw);
        r.Frame(Draw);
        both = true;
        r.Frame(Draw);
        Assert.Equal((60f, 0f), (a, b)); // It was gone and starts at the top.
    }

    [Test]
    public void ManyScrollAreasOneAfterAnother()
    {
        var r = new UiRig();
        for (int i = 0; i < 100; i++)
        {
            r.Frame(() =>
            {
                r.Ui.BeginScroll(new UiId("s", i), 0, 0, 10, 10, 20);
                r.Ui.EndScroll();
            });
        }

        r.Frame(() => { });
        r.Frame(() => { });
        r.Frame(() => Assert.True(Throws(() =>
        {
            for (int i = 0; i < 9; i++)
            {
                r.Ui.BeginScroll(new UiId("t", i), 0, 0, 10, 10, 20);
                r.Ui.EndScroll();
            }
        })));
    }

    [Test]
    public void OnlyOneFreeFingerIsThePointer()
    {
        int clicks = 0;
        var r = new Rig(ui => clicks += ui.Interact("a", 0, 0, 100, 100, out _) ? 1 : 0);
        r.Window.Begin(5, 10, 10);
        r.Window.ClaimTouch(5); // The stick.
        r.Frame();
        Assert.True(r.Ui.Pointer.X < 0);
        r.Tap(50, 50);
        Assert.Equal(1, clicks);
        r.End(5);
        Assert.Equal(1, clicks);

        r.Begin(50, 50); // Claimed later.
        r.Window.ClaimTouch(1);
        r.Frame();
        r.End();
        Assert.Equal(1, clicks);

        r.Begin(500, 500);
        r.Begin(50, 50, 2); // Second finger.
        r.End(2);
        r.End();
        Assert.Equal(1, clicks);
        r.Begin(500, 500);
        r.Begin(50, 50, 2);
        r.End();
        r.End(2);
        Assert.Equal(1, clicks);

        r.Begin(50, 50);
        r.End(cancelled: true);
        Assert.Equal(1, clicks);
        r.Begin(50, 50);
        r.Window.Focused = false;
        r.Frame();
        r.Window.Focused = true;
        r.End();
        Assert.Equal(1, clicks);
        r.Tap(50, 50);
        Assert.Equal(2, clicks);
    }

    [Test]
    public void AScreenIgnoresTheFingerThatWasThereBefore()
    {
        var hud = new HudRenderer(FakeGl.Create());
        var ui = new UiContext(hud);
        var window = new FakeTouchWindow();
        var screens = new ScreenStack();
        var second = new Panel(null);
        var first = new Panel(() => screens.Push(second));
        void Frame(double dt = 0.01)
        {
            ui.BeginFrame(window, dt);
            screens.Update(ui, dt);
            FakeGl.Frame(hud, window.Width, window.Height, () =>
            {
                screens.Draw(ui);
                ui.EndFrame();
            });
            window.PumpEvents();
        }

        screens.Push(first);
        Frame();
        window.Begin(1, 50, 50);
        Frame();
        Frame(0.5); // A long press opens the second one.
        Assert.Equal(2, screens.Count);
        Frame(0.5);
        window.End(1);
        Frame();
        Assert.Equal((0, 0), (second.Clicks, second.Rights));
        window.Begin(1, 50, 50);
        Frame();
        window.End(1);
        Frame();
        Assert.Equal(1, second.Clicks);

        // The game opens one while a finger is down.
        window.Begin(1, 50, 50);
        Frame();
        screens.Push(new Panel(null));
        screens.Pop();
        Frame();
        window.End(1);
        Frame();
        Assert.Equal(1, second.Clicks);
    }

    [Test]
    public void TheScaleFitsFingers()
    {
        foreach ((int w, int h, float density, float scale, double units) in new[]
        {
            (2400, 1080, 2.625f, 1.96875f, 549), // 411 dp
            (1280, 800, 1f, 1f, 800), // 800 dp
            (2560, 1600, 2f, 2f, 800),
            (1280, 720, float.NaN, 1f, 720),
        })
        {
            var r = new Rig(_ => { });
            (r.Window.Width, r.Window.Height, r.Window.Density) = (w, h, density);
            r.Frame();
            Assert.Equal((scale, units), (r.Ui.Scale, Math.Round(r.Ui.Height)), $"{w}x{h}");
        }

        var user = new Rig(_ => { });
        user.Ui.UserScale = 2;
        user.Frame();
        Assert.Equal(Unit * 2, user.Ui.Scale);
    }

    [Test]
    public void TheSafeAreaComesFromTheWindow()
    {
        int clicks = 0;
        var r = new Rig(ui => clicks += ui.Button("a", "", 0, 0, 10, 10) ? 1 : 0);
        r.Window.SafeArea = new SafeInsets(100, 20, 60, 30);
        r.Frame();
        Assert.Equal((100f, 20f), (r.Quads[0].X, r.Quads[0].Y));
        Assert.Near(2240 / Unit, r.Ui.Width, 0.01);
        Assert.Near(1030 / Unit, r.Ui.Height, 0.01);
        r.Tap(105 / Unit, 25 / Unit);
        r.Tap(95 / Unit, 25 / Unit);
        Assert.Equal(1, clicks);
    }

    [Test]
    public void AnAreaInPixelsIsWhereItIsDrawn()
    {
        var r = new Rig(ui => ui.Rect(30, 50, 200, 64, 0xFFFFFFFF));
        r.Window.SafeArea = new SafeInsets(100, 20, 60, 30);
        r.Frame();
        (float left, float top, float width, float height) = r.Ui.ToPixels(30, 50, 200, 64);
        Assert.Equal((r.Quads[0].X, r.Quads[0].Y), (left, top));
        Assert.Near(r.Quads[0].W, width, 0.01);
        Assert.Near(r.Quads[0].H, height, 0.01);
        Assert.Near(100 + (30 * Unit), left, 0.01);
    }

    [Test]
    public void TheKeyboardFollowsTheTextField()
    {
        string text = "";
        int clicks = 0;
        var r = new Rig(ui =>
        {
            ui.TextField("t", ref text, 50, 0, 400, 200);
            clicks += ui.Button("b", "", 0, 440, 200, 64) ? 1 : 0;
            ui.Shade();
        });
        r.Window.SafeArea = new SafeInsets(0, 0, 0, 40);
        r.Begin(50, 410);
        Assert.False(r.Window.TextInputActive);
        r.End();
        Assert.True(r.Window.TextInputActive);
        r.Window.Typed = new string('a', 40);
        r.Frame();
        Assert.Equal(40, text.Length);

        // The lower edge of the field with its gap is at the upper edge of the keyboard.
        r.Window.KeyboardInset = 600;
        r.Frame();
        Assert.Near((600 - 40) / Unit, r.Ui.KeyboardInset, 0.01);
        float bottom = r.Quads[1].Y + r.Quads[1].H;
        Assert.Near(1080 - 600 - (8 * Unit), bottom, 0.01);
        Assert.Equal((0f, 0f, 2400f, 1080f), (r.Quads[^1].X, r.Quads[^1].Y, r.Quads[^1].W, r.Quads[^1].H));
        r.Tap(50, (bottom / Unit) + 20); // The button moved too.
        Assert.Equal(1, clicks);
        Assert.False(r.Ui.IsTyping || r.Window.TextInputActive);
        r.Frame();
        Assert.Near((400 + 32) * Unit, r.Quads[1].Y + r.Quads[1].H, 0.01);
    }

    [Test]
    public void EnterDoneAndTheClosedKeyboardLeaveTheField()
    {
        string text = "";
        var r = new Rig(ui => ui.TextField("t", ref text, 50, 0, 0, 200));
        foreach (Key key in new[] { Key.Enter, Key.NumpadEnter })
        {
            r.Tap(50, 10);
            Assert.True(r.Ui.IsTyping);
            r.Window.Hit.Add(key);
            r.Frame();
            Assert.False(r.Ui.IsTyping || r.Window.TextInputActive, key.ToString());
        }

        r.Tap(50, 10);
        r.Window.Typed = "ab\r";
        r.Frame();
        Assert.Equal("ab", text);
        Assert.False(r.Ui.IsTyping || r.Window.TextInputActive);

        r.Tap(50, 10);
        r.Window.TextInputActive = false; // The player closed it.
        r.Frame();
        Assert.False(r.Ui.IsTyping || r.Window.TextInputActive);
        r.Tap(50, 10);
        Assert.True(r.Ui.IsTyping && r.Window.TextInputActive);
    }

    [Test]
    public void ARunWithoutAPlayerKeepsTheSize()
    {
        var hud = new HudRenderer(FakeGl.Create());
        var ui = new UiContext(hud);
        var window = new FakeTouchWindow { SafeArea = new SafeInsets(10, 0, 0, 0) };
        window.Begin(1, 50, 50);
        window.Hit.Add(Key.Escape);
        ui.BeginFrame(window, 0.01, attended: false);
        Assert.Equal((Unit, 10f), (ui.Scale, ui.SafeArea.Left));
        Assert.True(ui.Touch);
        Assert.False(ui.BackPressed || ui.IsHovered(-1000, -1000, 5000, 5000));
    }

    [Test]
    public void ATouchMenuAllocatesNothing()
    {
        using NoGcScope scope = NoGcScope.Enter();
        var hud = new HudRenderer(FakeGl.Create());
        FakeGl.Recording = false;
        var ui = new UiContext(hud);
        string text = "abc";
        double value = 0;
        void Frames(int count)
        {
            for (int i = 0; i < count; i++)
            {
                // The fake window allocates, so the finger comes as plain input.
                int step = i % 20;
                var input = new UiInput
                {
                    Touch = true, Density = 2, X = i % 300, Y = 200 + (step * (i % 3)), Pressed = step == 0, Down = step < 15,
                    TouchCancelled = step > 15,
                };
                ui.BeginFrame(input, 1280, 720, 0.05);
                hud.Begin(1280, 720);
                float offset = ui.BeginScroll("list", 0, 0, 300, 300, 900);
                ui.Button("a", "Text", 0, 100 - offset, 100, 64);
                ui.TextField("t", ref text, 20, 100, 100 - offset, 100);
                ui.Slider("s", "Text", ref value, 0, 1, 200, 100 - offset, 100, "x");
                ui.RightClicked(0, 0, 300, 300);
                ui.EndScroll();
                ui.EndFrame();
                hud.End();
            }
        }

        Frames(1000);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Frames(1000);
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private sealed class Panel(Action? held) : IScreen
    {
        public int Clicks { get; private set; }

        public int Rights { get; private set; }

        public bool PausesGame => true;

        public void Update(UiContext ui, double dt)
        {
        }

        public void Draw(UiContext ui)
        {
            Clicks += ui.Interact("a", 0, 0, 500, 500, out _) ? 1 : 0;
            if (ui.RightClicked(0, 0, 500, 500))
            {
                Rights++;
                held?.Invoke();
            }
        }
    }
}
