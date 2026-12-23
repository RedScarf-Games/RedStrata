using System;
using System.Collections.Generic;
using RedStrata.Testing;

namespace RedStrata.UI.Tests;

public sealed class ScreenTests
{
    private static readonly List<string> Log = new();

    /// <summary>A screen with a button at (0, 0, 100, 40) and a text field at (0, 50).</summary>
    private sealed class Page(string name) : IScreen
    {
        public string Text = "";

        public bool PausesGame { get; set; }

        public Action<UiContext>? OnUpdate { get; set; }

        public Action? OnClick { get; set; }

        public Func<bool>? Back { get; set; }

        public Action? Closed { get; set; }

        public void Update(UiContext ui, double dt)
        {
            Log.Add(name + ":update");
            OnUpdate?.Invoke(ui);
        }

        public void Draw(UiContext ui)
        {
            Log.Add(name + (ui.InputEnabled ? ":draw" : ":under"));
            if (ui.Button("ok", name, 0, 0, 100, 40))
            {
                Log.Add(name + ":click");
                OnClick?.Invoke();
            }

            ui.TextField("text", ref Text, 20, 0, 50, 100);
        }

        public bool OnBack() => Back?.Invoke() ?? true;

        public void OnClosed()
        {
            Log.Add(name + ":closed");
            Closed?.Invoke();
        }
    }

    private static string Take()
    {
        string all = string.Join(' ', Log);
        Log.Clear();
        return all;
    }

    /// <summary>Opens screens and runs the frame that belongs to it.</summary>
    private static UiRig Open(params Page[] pages)
    {
        var r = new UiRig();
        foreach (Page page in pages)
        {
            r.Screens.Push(page);
        }

        Settle(r);
        return r;
    }

    /// <summary>The frame in which the game changed the stack: its input is not for the screens.</summary>
    private static void Settle(UiRig r)
    {
        r.ScreenFrame();
        Log.Clear();
    }

    [Test]
    public void OnlyTheTopScreenGetsInput()
    {
        var r = Open(new Page("a"), new Page("b"));
        r.ScreenClick(10, 10);
        Assert.Equal("b:update a:under b:draw b:click", Take());
        r.Screens.Pop();
        Assert.Equal("b:closed", Take());
        Settle(r);
        r.ScreenClick(10, 10);
        Assert.Equal("a:update a:draw a:click", Take());
    }

    [Test]
    public void ChangesApplyAfterTheScreenReturns()
    {
        var a = new Page("a");
        var b = new Page("b") { PausesGame = true };
        var r = Open(a);
        a.OnUpdate = _ =>
        {
            r.Screens.Push(b);
            Assert.Equal(1, r.Screens.Count);
            Assert.True(r.Screens.Top == a && !r.Screens.PausesGame);
        };
        r.ScreenClick(10, 10);
        Assert.Equal("a:update a:under b:under", Take()); // The click is not for the screen that just opened.
        Assert.True(r.Screens.Top == b && r.Screens.PausesGame);
        a.OnUpdate = null;

        // The same from a button, which is pressed in Draw.
        b.OnClick = () =>
        {
            r.Screens.Clear();
            r.Screens.Push(a);
            Assert.Equal(2, r.Screens.Count);
        };
        r.ScreenClick(10, 10);
        Assert.Equal("b:update a:under b:draw b:click b:closed a:closed", Take());
        Assert.True(r.Screens.Top == a && r.Screens.Count == 1);
        r.ScreenClick(10, 10);
        Assert.Equal("a:update a:draw a:click", Take());
    }

    [Test]
    public void EveryCloseIsReportedOnce()
    {
        Page a = new("a"), b = new("b"), c = new("c");
        var r = Open(a, b);
        r.Screens.Replace(c);
        r.Screens.Pop();
        r.Screens.Pop();
        r.Screens.Pop();
        Assert.Equal("b:closed c:closed a:closed", Take());
        r.Screens.Replace(a);
        r.Screens.Clear();
        r.Screens.Clear();
        Assert.Equal("a:closed", Take());
        Assert.False(r.Screens.IsOpen || r.Screens.Top is not null);

        // Closing one screen opens another.
        a.Closed = () => r.Screens.Push(b);
        r.Screens.Push(a);
        r.Screens.Pop();
        Assert.True(r.Screens.Top == b && r.Screens.Count == 1);
    }

    [Test]
    public void BackClosesTheTopScreenAndIsUsedUp()
    {
        var a = new Page("a");
        var b = new Page("b");
        var r = Open(a, b);
        r.ScreenFrame(new UiInput { Back = true });
        Assert.Equal("b:update b:closed a:under", Take());
        Assert.False(r.Ui.BackPressed);
        a.Back = () =>
        {
            r.Screens.Push(b);
            return false;
        };
        r.ScreenFrame(new UiInput { Back = true });
        Assert.True(r.Screens.Count == 2 && r.Screens.Top == b);

        // A screen that already changed the stack for this key does not close twice.
        r.Screens.Clear();
        r.Screens.Push(b);
        r.Screens.Push(a);
        Settle(r);
        a.OnUpdate = ui =>
        {
            if (ui.BackPressed)
            {
                r.Screens.Pop();
            }
        };
        r.ScreenFrame(new UiInput { Back = true });
        Assert.True(r.Screens.Count == 1 && r.Screens.Top == b);
        Assert.False(r.Ui.BackPressed);

        // Without screens it is left for the game.
        r.Screens.Clear();
        r.ScreenFrame(new UiInput { Back = true });
        Assert.True(r.Ui.BackPressed);
    }

    [Test]
    public void AScreenOpenedBeforeTheUpdateDoesNotSeeTheKeyThatOpenedIt()
    {
        var a = new Page("a");
        var r = Open();
        r.Screens.Push(a);
        r.At = (10, 10);
        r.ScreenFrame(new UiInput { Back = true, Pressed = true, Typed = "e" });
        Assert.Equal("a:update a:draw", Take());
        Assert.True(r.Screens.IsOpen && !r.Ui.BackPressed);
        r.ScreenFrame(new UiInput { Pressed = true });
        Assert.Equal("a:update a:draw a:click", Take());

        // One opened by a button gets everything of the next frame.
        var b = new Page("b");
        a.OnClick = () => r.Screens.Push(b);
        r.ScreenClick(10, 10);
        Take();
        r.ScreenClick(10, 10);
        Assert.Equal("b:update a:under b:draw b:click", Take());
    }

    [Test]
    public void OnBackMayCloseOrReplaceTheScreenItself()
    {
        Page a = new("a"), b = new("b"), c = new("c");
        var r = Open(a, b);
        b.Back = () =>
        {
            r.Screens.Pop();
            return true;
        };
        r.ScreenFrame(new UiInput { Back = true });
        Assert.True(r.Screens.Count == 1 && r.Screens.Top == a);
        r.Screens.Push(b);
        r.ScreenFrame();
        b.Back = () =>
        {
            r.Screens.Replace(c);
            return true;
        };
        r.ScreenFrame(new UiInput { Back = true });
        Assert.True(r.Screens.Count == 2 && r.Screens.Top == c);
        c.Back = () =>
        {
            r.Screens.Push(b);
            return true;
        };
        r.ScreenFrame(new UiInput { Back = true });
        Assert.True(r.Screens.Count == 2 && r.Screens.Top == b);
        Assert.True(Take().EndsWith("c:closed a:under b:under", StringComparison.Ordinal));
    }

    [Test]
    public void BackInATextFieldKeepsTheScreen()
    {
        var a = new Page("a");
        var r = Open(a);
        r.ScreenClick(10, 60);
        r.ScreenFrame(new UiInput { Typed = "Ёж" });
        Assert.Equal("Ёж", a.Text);
        r.ScreenFrame(new UiInput { Back = true });
        Assert.True(r.Screens.IsOpen && !r.Ui.IsTyping);
        r.ScreenFrame(new UiInput { Back = true });
        Assert.False(r.Screens.IsOpen);
    }

    [Test]
    public void AnotherScreenEndsTyping()
    {
        Page a = new("a"), b = new("b");
        var r = Open(a);
        r.ScreenClick(10, 60);
        Assert.True(r.Ui.IsTyping);
        a.OnUpdate = _ => r.Screens.Push(b);
        r.ScreenFrame();
        Assert.False(r.Ui.IsTyping);
        r.ScreenFrame(new UiInput { Typed = "x" });
        Assert.Equal(("", ""), (a.Text, b.Text));

        // Opened by the game, outside the screens.
        a.OnUpdate = null;
        r.ScreenClick(10, 60);
        r.Screens.Push(a);
        r.ScreenFrame(new UiInput { Typed = "x" });
        r.ScreenFrame();
        Assert.False(r.Ui.IsTyping);
    }

    [Test]
    public void AForgottenClipDoesNotReachTheNextScreen()
    {
        var r = Open(new Page("a"), new Page("b"));
        r.Screens.Clear();
        r.Screens.Push(new Clipper());
        r.Screens.Push(new Page("b"));
        r.ScreenFrame();
        Assert.True(r.Quads.Count > 0);
    }

    private sealed class Clipper : IScreen
    {
        public bool PausesGame => false;

        public void Update(UiContext ui, double dt)
        {
        }

        public void Draw(UiContext ui) => ui.Clip(0, 0, 0, 0);
    }
}
