using System;
using System.Linq;
using RedStrata.Render.GL.Tests;
using RedStrata.Testing;

namespace RedStrata.UI.Tests;

public sealed class WidgetTests
{
    private static readonly UiOptions Scaled = new() { DesignWidth = 1050, DesignHeight = 720, ScaleStep = 0, MinScale = 0 };

    [Test]
    public void UnitsMatchTheJavaCanvas()
    {
        // GameUi: scale = min(width / 1050, height / 720), size = round(pixels / scale).
        foreach ((int w, int h, int unitsX, int unitsY) in new[]
        {
            (1050, 720, 1050, 720), (1920, 1080, 1280, 720), (2560, 1440, 1280, 720), (1024, 768, 1050, 788), (800, 600, 1050, 788),
        })
        {
            var r = new UiRig(w, h, Scaled);
            r.Frame(() => r.Ui.Rect(r.Ui.Width - 10, r.Ui.Height - 10, 10, 10, 0xffffffff));
            Assert.Equal((double)unitsX, Math.Round(r.Ui.Width));
            Assert.Equal((double)unitsY, Math.Round(r.Ui.Height));
            FakeGl.Quad q = r.Quads[0];
            Assert.True(Math.Abs(q.X + q.W - w) < 0.01 && Math.Abs(q.Y + q.H - h) < 0.01, $"{w}x{h}: {q}");
        }
    }

    [Test]
    public void TheDefaultScaleGoesInHalfSteps()
    {
        foreach ((int h, float scale) in new[] { (360, 1f), (720, 1f), (900, 1f), (1080, 1.5f), (1440, 2f), (2160, 3f) })
        {
            var r = new UiRig(1280, h);
            r.Frame(() => { });
            Assert.Equal(scale, r.Ui.Scale, $"{h}");
        }

        // The nearest step, so there may be fewer units than the design has.
        var low = new UiRig(1280, 1000);
        low.Frame(() => { });
        Assert.Equal((1.5f, 667.0), (low.Ui.Scale, Math.Round(low.Ui.Height)));
    }

    [Test]
    public void UserScaleAndSafeArea()
    {
        var r = new UiRig(1400, 820);
        r.Ui.UserScale = 9;
        Assert.Equal(3f, r.Ui.UserScale);
        r.Ui.UserScale = float.NaN;
        Assert.Equal(1f, r.Ui.UserScale);
        r.Ui.UserScale = 2;
        r.Ui.SafeArea = (100, 60, 20, 40);
        r.At = (120, 80);
        r.Frame(() =>
        {
            r.Ui.Rect(0, 0, 5, 5, 0xff112233);
            r.Ui.Shade();
        });
        Assert.Equal(2f, r.Ui.Scale);
        Assert.Equal((640f, 360f), (r.Ui.Width, r.Ui.Height));
        Assert.Equal((10f, 10f), r.Ui.Pointer);
        Assert.Equal((100f, 60f, 10f, 10f, 0xff112233u), (r.Quads[0].X, r.Quads[0].Y, r.Quads[0].W, r.Quads[0].H, r.Quads[0].Argb));
        Assert.Equal((0f, 0f, 1400f, 820f), (r.Quads[1].X, r.Quads[1].Y, r.Quads[1].W, r.Quads[1].H));
    }

    [Test]
    public void AMinimisedWindowIsHarmless()
    {
        var r = new UiRig(0, 0, Scaled);
        string text = "abc";
        double value = 1;
        r.Frame(() =>
        {
            r.Ui.Button("b", "Text", 0, 0, 100, 40);
            r.Ui.TextField("t", ref text, 10, 0, 50, 100);
            r.Ui.Slider("s", "S", ref value, 0, 2, 0, 90, 100);
            r.Ui.Tooltip("tip");
        });
        Assert.True(r.Quads.All(q => float.IsFinite(q.X) && float.IsFinite(q.W)));
    }

    [Test]
    public void AClickCountsOnceForTheFirstWidget()
    {
        var r = new UiRig();
        int first = 0, second = 0, right = 0;
        void Draw()
        {
            first += r.Ui.Button("a", "A", 10, 10, 100, 40) ? 1 : 0;
            second += r.Ui.Button("b", "B", 50, 20, 100, 40) ? 1 : 0;
            right += r.Ui.RightClicked(0, 0, 200, 200) ? 1 : 0;
            right += r.Ui.RightClicked(0, 0, 200, 200) ? 1 : 0;
        }

        r.Click(60, 30, Draw);
        Assert.Equal((1, 0), (first, second));
        r.Frame(Draw, new UiInput { Down = true }); // Still down.
        Assert.Equal((1, 0), (first, second));
        r.Click(140, 30, Draw);
        Assert.Equal((1, 1), (first, second));
        r.Click(500, 500, Draw);
        Assert.Equal((1, 1, 0), (first, second, right));
        r.At = (60, 30);
        r.Frame(Draw, new UiInput { RightPressed = true });
        Assert.Equal((1, 1, 1), (first, second, right));
    }

    [Test]
    public void AColourWithoutAlphaDrawsNothingVisible()
    {
        var r = new UiRig();
        r.Frame(() =>
        {
            r.Ui.Text("abc", 0, 0, color: 0);
            r.Ui.Text("abc", 0, 0, color: 0x00ffffff);
            r.Ui.TextCentered("abc", 100, 0, color: 0);
            Assert.Equal(20f, r.Ui.TextWrapped("abc", 0, 0, 100, color: 0));
            r.Ui.Shade(0);
        });
        Assert.True(r.Quads.All(q => q.Argb >> 24 == 0), r.Written());
        r.Frame(() =>
        {
            r.Ui.Shade();
            r.Ui.Shade(0x40ff0000);
            r.Ui.Text("a", 0, 0);
        });
        Assert.SequenceEqual(new[] { r.Ui.Theme.Shade, 0x40ff0000u, r.Ui.Theme.Text }, r.Quads.Select(q => q.Argb).ToArray());
    }

    [Test]
    public void HoverLeavesTheClickAlone()
    {
        var r = new UiRig();
        r.Click(20, 20, () =>
        {
            Assert.True(r.Ui.IsHovered(10, 10, 20, 20));
            Assert.False(r.Ui.IsHovered(21, 10, 20, 20));
            r.Ui.Clip(0, 0, 15, 15);
            Assert.False(r.Ui.IsHovered(10, 10, 20, 20));
            r.Ui.Unclip();
            r.Ui.InputEnabled = false;
            Assert.False(r.Ui.IsHovered(10, 10, 20, 20));
            r.Ui.InputEnabled = true;
            Assert.True(r.Ui.Interact("a", 10, 10, 20, 20, out _));
            Assert.True(r.Ui.IsHovered(10, 10, 20, 20));
        });
    }

    [Test]
    public void NoInputHasNoPointer()
    {
        var hud = new Render.GL.HudRenderer(FakeGl.Create());
        var ui = new UiContext(hud) { SafeArea = (50, 50, 0, 0) };
        ui.BeginFrame(UiInput.None, 1280, 720, 0.01);
        Assert.False(ui.Interact("a", 0, 0, 100, 100, out bool hovered) || hovered || ui.IsHovered(-1000, -1000, 5000, 5000));
        Assert.False(ui.RightClicked(0, 0, 100, 100) || ui.BackPressed || ui.Shift);
    }

    [Test]
    public void ButtonsHaveTheirOwnTextSizeAndSlidersTheirOwnValue()
    {
        var r = new UiRig();
        double value = 0.25;
        r.Frame(() => r.Ui.Button("a", "ab", 0, 0, 200, 60, size: 32));
        Assert.Equal((68f, 14f, 32f), (r.Quads[1].X, r.Quads[1].Y, r.Quads[1].W));
        r.Frame(() => r.Ui.Slider("s", "View", ref value, 0, 1, 0, 0, 200, "64 m"));
        Assert.Equal("View64m", r.Written());
    }

    [Test]
    public void ADisabledButtonKeepsTheClick()
    {
        var r = new UiRig();
        bool clicked = false;
        r.Click(20, 20, () =>
        {
            clicked |= r.Ui.Button("a", "A", 10, 10, 100, 40, enabled: false);
            clicked |= r.Ui.Button("b", "B", 10, 10, 100, 40);
        });
        Assert.False(clicked);
    }

    [Test]
    public void NoInputWhileDisabled()
    {
        var r = new UiRig();
        r.At = (20, 20);
        r.Frame(() =>
        {
            Assert.True(r.Ui.BackPressed);
            Assert.Equal(2f, r.Ui.Wheel);
            r.Ui.InputEnabled = false;
            Assert.False(r.Ui.BackPressed);
            Assert.Equal(0f, r.Ui.Wheel);
            Assert.False(r.Ui.Interact("a", 0, 0, 50, 50, out bool hovered) || hovered || r.Ui.RightClicked(0, 0, 50, 50));
        }, new UiInput { Pressed = true, RightPressed = true, Back = true, Wheel = 2 });
        Assert.True(r.Ui.InputEnabled is false);
        r.Frame(() => Assert.True(r.Ui.InputEnabled));
    }

    [Test]
    public void ALongLabelGetsSmaller()
    {
        var r = new UiRig(2560, 1440); // Scale 2: glyphs of 32 pixels.
        r.Frame(() => r.Ui.Button("a", "1234567890", 0, 0, 108, 40));
        FakeGl.Quad[] glyphs = r.Quads.Where(q => !q.IsFlat).ToArray();
        Assert.Equal(10, glyphs.Length);
        Assert.True(glyphs[0].X >= 0 && glyphs[^1].X + glyphs[^1].W <= 216, $"{glyphs[0]} {glyphs[^1]}");
        Assert.Equal(16f, glyphs[0].W);
    }

    [Test]
    public void SpritesReplaceFlatButtons()
    {
        var r = new UiRig(theme: new UiTheme { ButtonSprite = 3, PanelSprite = 5 });
        r.Frame(() => r.Ui.Button("a", "", 0, 0, 100, 40));
        Assert.Equal(1, r.Quads.Count); // Without an atlas the HUD draws the sprite flat, in its tint.
        Assert.Equal(0xffffffffu, r.Quads[0].Argb);
    }

    [Test]
    public void ASliderFollowsThePointerUntilRelease()
    {
        var r = new UiRig();
        double value = 50;
        bool changed = false;
        void Draw() => changed = r.Ui.Slider("s", "Volume", ref value, 0, 200, 100, 100, 200);
        r.Frame(Draw);
        Assert.Equal("Volume25%", r.Written());
        r.Click(200, 128, Draw);
        Assert.True(changed);
        Assert.Equal(100.0, value);
        r.At = (900, 500); // Outside, still down.
        r.Frame(Draw, new UiInput { Down = true });
        Assert.Equal(200.0, value);
        r.Frame(Draw, new UiInput { Down = true });
        Assert.False(changed);
        r.At = (150, 128);
        r.Frame(Draw);
        Assert.Equal(200.0, value);
        r.Frame(Draw, new UiInput { Down = true }); // The press was elsewhere.
        Assert.Equal(200.0, value);
        r.Frame(Draw, new UiInput { Pressed = true }); // Down and up within one frame.
        Assert.Equal(50.0, value);
        r.At = (300, 128);
        r.Frame(Draw);
        Assert.Equal(50.0, value);

        // The end is exactly the maximum.
        value = 0.3;
        r.Click(300 - 0.001f, 128, () => r.Ui.Slider("s", "", ref value, 0.3, 0.9, 100, 100, 200));
        r.At = (900, 128);
        r.Frame(() => r.Ui.Slider("s", "", ref value, 0.3, 0.9, 100, 100, 200), new UiInput { Down = true });
        Assert.Equal(0.9, value);
        r.Frame(() => { });
        value = 50;

        // A range without a size and a broken value do nothing.
        r.Click(150, 128, () => Assert.False(r.Ui.Slider("s", "", ref value, 3, 3, 100, 100, 200)));
        value = double.NaN;
        r.Frame(Draw);
        Assert.Equal("Volume0%", r.Written());
    }

    [Test]
    public void ListRowsHaveTheirOwnIds()
    {
        Assert.True(new UiId("row", 1) == new UiId(new string("row".ToCharArray()), 1));
        Assert.True(new UiId("row", 1) != new UiId("row", 2) && new UiId("row") != "col" && default(UiId) != "");
        var r = new UiRig();
        double[] values = { 0, 0 };
        void Draw()
        {
            for (int i = 0; i < 2; i++)
            {
                r.Ui.Slider(new UiId("s", i), "", ref values[i], 0, 1, 0, i * 50, 100);
            }
        }

        r.Click(100 - 1, 50 + 25, Draw);
        Assert.Equal(0.0, values[0]);
        Assert.True(values[1] > 0.9);
    }

    [Test]
    public void ClipCutsDrawingAndThePointer()
    {
        var r = new UiRig(2560, 1440);
        int clicks = 0;
        void Draw()
        {
            r.Ui.Clip(10, 10, 100, 50);
            r.Ui.Rect(0, 0, 20, 20, 0xffffffff);
            r.Ui.Rect(200, 0, 20, 20, 0xffffffff);
            clicks += r.Ui.Interact("a", 0, 0, 500, 500, out _) ? 1 : 0;
            r.Ui.Unclip();
            r.Ui.Rect(0, 0, 20, 20, 0xffffffff);
        }

        r.Click(300, 300, Draw);
        Assert.Equal(0, clicks);
        Assert.Equal(2, r.Quads.Count);
        Assert.Equal((20f, 20f, 20f, 20f), (r.Quads[0].X, r.Quads[0].Y, r.Quads[0].W, r.Quads[0].H));
        Assert.Equal((0f, 0f, 40f, 40f), (r.Quads[1].X, r.Quads[1].Y, r.Quads[1].W, r.Quads[1].H));
        r.Click(100, 100, Draw);
        Assert.Equal(1, clicks);
    }

    [Test]
    public void TextWrapsAtSpacesAndInsideLongWords()
    {
        var r = new UiRig();
        float height = 0;
        string Wrap(string text, float w)
        {
            r.Frame(() => height = r.Ui.TextWrapped(text, 0, 0, w));
            return r.Written();
        }

        Assert.Equal("one~two~three", Wrap("one two  three", 5 * 16));
        Assert.Equal(60f, height);
        Assert.Equal("onetwo~three", Wrap("one two three", 7 * 16));
        Assert.Equal("abcd~efg~h", Wrap("abcdefg h", 4 * 16));
        Assert.Equal("a~b", Wrap("ab", 1));
        Assert.Equal("a~b", Wrap("a\r\n\nb", 100));
        Assert.Equal(60f, height);
        Wrap("", 100);
        Assert.Equal(0f, height);
    }

    [Test]
    public void TextCanBeCentredAndMeasured()
    {
        var r = new UiRig(2560, 1440);
        r.Frame(() =>
        {
            Assert.Equal(3 * 16f, r.Ui.MeasureText("abc"));
            Assert.Equal(2 * 8f, r.Ui.MeasureText("ab\nc", 8));
            r.Ui.TextCentered("ab", 100, 10, 8, 0x80102030);
        });
        Assert.Equal((184f, 20f, 16f, 0x80102030u), (r.Quads[0].X, r.Quads[0].Y, r.Quads[0].W, r.Quads[0].Argb));
    }

    [Test]
    public void TheTooltipComesLastAndStaysInTheWindow()
    {
        var r = new UiRig();
        r.At = (1270, 715);
        r.Frame(() =>
        {
            r.Ui.Tooltip("Stone");
            r.Ui.Text("x", 0, 0);
        });
        Assert.Equal("x~Stone", r.Written());
        Assert.True(r.Quads.All(q => q.X >= 0 && q.X + q.W <= 1280 && q.Y + q.H <= 720));
        r.Frame(() => { });
        Assert.Equal(0, r.Quads.Count);
    }
}
