using System;
using RedStrata.Platform;
using RedStrata.Testing;

namespace RedStrata.App.Tests;

public sealed class InputTests
{
    /// <summary>A loop with 10 steps per second that writes what OnFrame and every OnStep see of a key, a button and the mouse.</summary>
    private sealed class Rig : IFrameCallbacks
    {
        private readonly FrameLoop _loop;
        private string _seen = "";

        public Rig(bool escapeQuits = true, double seconds = 0, Action<Rig>? before = null)
        {
            Jump = Input.Bind(Key.Space);
            Dig = Input.Bind(MouseButton.Left);
            _loop = new FrameLoop(Window, Input, this, 10, escapeQuits, seconds);
            before?.Invoke(this);
            _loop.Start();
        }

        public FakeWindow Window { get; } = new();

        public InputMap Input { get; } = new();

        public InputAction Jump { get; }

        public InputAction Dig { get; }

        /// <summary>Runs once, at the end of the next OnFrame.</summary>
        public Action? InFrame { get; set; }

        /// <summary>Runs once, at the end of the next OnStep.</summary>
        public Action? InStep { get; set; }

        public bool Ended { get; private set; }

        public string Run(double steps)
        {
            _seen = "";
            Window.TimeSeconds += steps / 10;
            Ended = !_loop.RunFrame();
            return _seen.TrimEnd();
        }

        public void Frame(double dt)
        {
            _seen += $"F[{Describe()}] ";
            Once(InFrame);
            InFrame = null;
        }

        public void Step(double dt)
        {
            _seen += $"S[{Describe()}] ";
            Once(InStep);
            InStep = null;
        }

        public void Draw()
        {
        }

        public void Drawn(bool last)
        {
        }

        private static void Once(Action? action) => action?.Invoke();

        /// <summary>J, D: held. A plus: pressed.</summary>
        private string Describe() =>
            (Jump.Held ? "J" : "") + (Jump.Pressed ? "+" : "") + (Dig.Held ? "D" : "") + (Dig.Pressed ? "+" : "")
            + (Input.LookX != 0 || Input.LookY != 0 ? $"{Input.LookX},{Input.LookY}" : "");
    }

    [Test]
    public void OneStepPerFrame()
    {
        var r = new Rig();
        Assert.Equal("F[] S[]", r.Run(1));
        r.Window.Press(Key.Space);
        Assert.Equal("F[J+] S[J+]", r.Run(1));
        Assert.Equal("F[J] S[J]", r.Run(1));
        r.Window.Release(Key.Space);
        Assert.Equal("F[] S[]", r.Run(1));
    }

    [Test]
    public void ATapBetweenTwoStepsIsSeenByExactlyOneStep()
    {
        var r = new Rig();
        r.Window.Tap(Key.Space);
        Assert.Equal("F[+]", r.Run(0.25));
        Assert.Equal("F[]", r.Run(0.25));
        r.Window.Tap(Key.Space); // Counts as one with the first.
        Assert.Equal("F[+]", r.Run(0.25));
        Assert.Equal("F[] S[J+] S[]", r.Run(1.5));
        Assert.Equal("F[] S[]", r.Run(1));
    }

    [Test]
    public void OnlyTheFirstOfSeveralStepsSeesThePress()
    {
        var r = new Rig();
        r.Window.Press(Key.Space);
        Assert.Equal("F[J+] S[J+] S[J]", r.Run(2));
    }

    [Test]
    public void TheMouseIsCapturedAtTheStartAndLooks()
    {
        var r = new Rig();
        r.Window.Move(5, 5); // Before the game had the mouse.
        Assert.Equal("F[]", r.Run(0));
        Assert.True(r.Input.MouseCaptured && r.Window.MouseCaptured);
        r.Window.Move(2, -3);
        Assert.Equal("F[2,-3]", r.Run(0));
        Assert.Equal("F[]", r.Run(0));
        Assert.Equal("capture", string.Join(' ', r.Window.Calls.FindAll(c => c != "swap")));
    }

    [Test]
    public void AGameThatStartsInAMenuDoesNotCapture()
    {
        var r = new Rig(before: r => r.Input.CaptureMouse = false);
        r.Window.Press(Key.Space);
        Assert.Equal("F[J+] S[J+]", r.Run(1));
        Assert.False(r.Window.MouseCaptured);
        r.InFrame = () => r.Input.CaptureMouse = true;
        r.Run(0);
        Assert.True(r.Window.MouseCaptured);
    }

    [Test]
    public void AWindowThatStartsWithoutFocusNeedsAClick()
    {
        var r = new Rig(before: r => r.Window.StartWithoutFocus());
        r.Run(1);
        r.Window.SetFocus(true);
        r.Window.Press(Key.Space);
        Assert.Equal("F[] S[]", r.Run(1));
        Assert.False(r.Input.MouseCaptured);
        r.Window.Tap(MouseButton.Right);
        Assert.Equal("F[J] S[J]", r.Run(1));
        Assert.True(r.Input.MouseCaptured);
    }

    [Test]
    public void FocusLossReleasesEverythingAndStepsGoOn()
    {
        var r = new Rig();
        r.Window.Press(Key.Space);
        r.Window.Press(MouseButton.Left);
        r.Run(0); // The press that the start of the capture swallows.
        r.Window.Release(MouseButton.Left);
        r.Run(1);
        r.Window.Tap(MouseButton.Left);
        Assert.Equal("F[J+]", r.Run(0.5)); // Latched, but the focus goes before a step.
        r.Window.SetFocus(false);
        r.Window.Move(4, 4);
        Assert.Equal("F[] S[]", r.Run(1));
        Assert.False(r.Input.MouseCaptured || r.Window.MouseCaptured);
        Assert.True(r.Input.CaptureMouse);
        Assert.Equal("F[] S[] S[]", r.Run(2));
    }

    [Test]
    public void TheRefocusClickIsSwallowedUntilItIsReleased()
    {
        foreach (bool capture in new[] { true, false })
        {
            var r = new Rig(before: r => r.Input.CaptureMouse = capture);
            r.Run(1);
            r.Window.SetFocus(false);
            r.Run(1);
            r.Window.SetFocus(true);
            r.Window.Press(MouseButton.Left);
            r.Window.Move(9, 9);
            Assert.Equal("F[] S[]", r.Run(1), $"{capture}");
            Assert.Equal(capture, r.Input.MouseCaptured);
            Assert.Equal("F[] S[]", r.Run(1), $"{capture}");
            r.Window.Release(MouseButton.Left);
            r.Window.Press(MouseButton.Left); // Between two frames.
            Assert.Equal("F[D+] S[D+]", r.Run(1), $"{capture}");
        }
    }

    /// <summary>A window that reports the loss for one pump although the focus and the click are already back, like the Windows one.</summary>
    [Test]
    public void ARefocusClickInThePumpOfTheLossIsSwallowedToo()
    {
        var r = new Rig();
        r.Run(1);
        r.Window.SetFocus(false);
        r.Window.Press(MouseButton.Left);
        Assert.Equal("F[] S[]", r.Run(1));
        Assert.False(r.Window.MouseCaptured);
        r.Window.SetFocus(true);
        Assert.Equal("F[] S[]", r.Run(1));
        Assert.True(r.Window.MouseCaptured);
        r.Window.Release(MouseButton.Left);
        r.Run(1);
        r.Window.Press(MouseButton.Left);
        Assert.Equal("F[D+] S[D+]", r.Run(1));
    }

    [Test]
    public void TheEscapeThatFreesTheMouseIsUsedUp()
    {
        var r = new Rig();
        r.Run(1);
        r.Input.Rebind(r.Jump, Key.Escape);
        r.Window.Press(Key.Escape);
        r.InFrame = () =>
        {
            r.Input.CaptureMouse = false; // The game opens its pause menu.
            Assert.False(r.Jump.Pressed || r.Jump.Held);
        };
        Assert.Equal("F[] S[]", r.Run(1));
        Assert.Equal("F[] S[]", r.Run(1));
        Assert.False(r.Ended);
    }

    [Test]
    public void FocusFromTheKeyboardWaitsForAClick()
    {
        var r = new Rig();
        r.Run(1);
        r.Window.SetFocus(false);
        r.Run(1);
        r.Window.SetFocus(true);
        r.Window.Press(Key.Space);
        Assert.Equal("F[] S[]", r.Run(1));
        Assert.Equal("F[] S[]", r.Run(1));
        Assert.False(r.Input.MouseCaptured);
        r.Window.Press(MouseButton.Left);
        r.Window.Move(9, 9);
        Assert.Equal("F[J] S[J]", r.Run(1));
        Assert.True(r.Input.MouseCaptured);
        r.Window.Move(1, 1);
        Assert.Equal("F[J1,1] S[J1,1]", r.Run(1));
        r.Window.Release(MouseButton.Left);
        r.Run(1);
        r.Window.Press(MouseButton.Left);
        Assert.Equal("F[JD+] S[JD+]", r.Run(1));
    }

    [Test]
    public void EscapeFreesTheMouseAndThenQuits()
    {
        var r = new Rig();
        r.Run(1);
        r.Window.Press(Key.Space);
        Assert.Equal("F[J+]", r.Run(0.5));
        r.Window.Tap(Key.Escape);
        r.Window.Move(3, 3);
        Assert.Equal("F[] S[]", r.Run(1));
        Assert.False(r.Input.MouseCaptured || r.Window.MouseCaptured || r.Ended);
        Assert.Equal("F[] S[]", r.Run(1)); // Space is still down.

        // A click takes it back, so Escape has to free it again.
        r.Window.Tap(MouseButton.Left);
        Assert.Equal("F[J] S[J]", r.Run(1));
        r.Window.Tap(Key.Escape);
        r.Run(1);
        Assert.False(r.Ended);
        r.Window.Tap(Key.Escape);
        Assert.Equal("F[] S[]", r.Run(1)); // The last frame is a whole one.
        Assert.True(r.Ended);
    }

    [Test]
    public void EscapeQuitsAtOnceInAMenu()
    {
        var r = new Rig(before: r => r.Input.CaptureMouse = false);
        r.Run(1);
        r.Window.Tap(Key.Escape);
        r.Run(1);
        Assert.True(r.Ended);
    }

    [Test]
    public void EscapeBelongsToTheGameIfItSaysSo()
    {
        var r = new Rig(escapeQuits: false);
        r.Run(1);
        r.Input.Rebind(r.Jump, Key.Escape);
        r.Window.Tap(Key.Escape);
        Assert.Equal("F[+] S[J+]", r.Run(1));
        Assert.True(r.Input.MouseCaptured);
        Assert.False(r.Ended);
    }

    [Test]
    public void OpeningAndClosingAMenu()
    {
        var r = new Rig();
        r.Run(1);
        r.Window.Tap(Key.Space);
        r.Window.Move(1, 0);
        r.InFrame = () =>
        {
            r.Input.CaptureMouse = false;
            Assert.False(r.Window.MouseCaptured);
            Assert.Equal(0.0, r.Input.LookX);
        };
        Assert.Equal("F[+1,0] S[]", r.Run(1)); // Losing the mouse drops what no step has seen.

        // In the menu actions work, and the click that closes it is not a click in the game.
        r.Window.Press(MouseButton.Left);
        r.Window.Press(Key.Space);
        r.InFrame = () =>
        {
            Assert.True(r.Dig.Pressed);
            r.Input.CaptureMouse = true;
            Assert.True(r.Input.MouseCaptured);
            Assert.False(r.Dig.Pressed || r.Dig.Held);
        };
        Assert.Equal("F[J+D+] S[J+]", r.Run(1));
        Assert.Equal("F[J] S[J]", r.Run(1));
        r.Window.Release(MouseButton.Left);
        r.Run(1);
        r.Window.Press(MouseButton.Left);
        Assert.Equal("F[JD+] S[JD+]", r.Run(1));
    }

    [Test]
    public void SettingCaptureAgainDoesNotTakeTheMouseBack()
    {
        var r = new Rig();
        r.Run(1);
        r.Window.Tap(Key.Escape);
        r.Run(1);
        r.Input.CaptureMouse = true;
        r.Run(1);
        Assert.False(r.Input.MouseCaptured);

        // Closing a menu without focus waits for the click too.
        r.Input.CaptureMouse = false;
        r.Window.SetFocus(false);
        r.Run(1);
        r.Input.CaptureMouse = true;
        r.Window.SetFocus(true);
        r.Run(1);
        Assert.False(r.Input.MouseCaptured);
    }

    [Test]
    public void AStepMayFreeTheMouse()
    {
        var r = new Rig();
        r.Run(1);
        r.Window.Press(Key.Space);
        r.InStep = () => r.Input.CaptureMouse = false;
        Assert.Equal("F[J+] S[J+] S[J]", r.Run(2));
        Assert.False(r.Window.MouseCaptured);
    }

    [Test]
    public void AnOpenMenuFreesTheMouseAndOnlyBindAlwaysWorks()
    {
        var r = new Rig(escapeQuits: false);
        InputAction menu = r.Input.BindAlways(Key.Escape);
        r.Run(1);
        r.Window.Press(Key.Space);
        r.Window.Tap(Key.Escape);
        r.Window.Move(1, 0);
        r.Window.Scroll(2);
        r.InFrame = () =>
        {
            Assert.True(menu.Pressed);
            Assert.Equal(2.0, r.Input.Wheel);
            r.Input.MenuOpen = true;
            Assert.True(menu.Pressed);
            Assert.Equal(0.0, r.Input.Wheel);
            Assert.Equal(0.0, r.Input.LookX);
        };
        r.InStep = () => Assert.True(menu.Pressed);
        Assert.Equal("F[J+1,0] S[]", r.Run(1));
        Assert.True(r.Input.CaptureMouse);
        Assert.False(r.Input.MouseCaptured || r.Window.MouseCaptured);

        // A click does not take the mouse back.
        r.Window.Press(MouseButton.Left);
        r.Window.Scroll(1);
        Assert.Equal("F[] S[]", r.Run(1));
        Assert.False(r.Window.MouseCaptured || menu.Pressed);
        Assert.Equal(0.0, r.Input.Wheel);

        // Neither the key nor the click that closes the menu reaches the game, but a key that was down before counts.
        r.Input.Rebind(r.Jump, Key.Space);
        InputAction closing = r.Input.Bind(Key.Escape);
        r.Window.Press(Key.Escape);
        r.Window.Scroll(3);
        r.InFrame = () =>
        {
            Assert.True(menu.Pressed);
            r.Input.MenuOpen = false;
            Assert.True(r.Window.MouseCaptured);
            Assert.Equal(0.0, r.Input.Wheel);
            Assert.False(r.Jump.Pressed || r.Dig.Held || closing.Held || closing.Pressed);
        };
        r.InStep = () => Assert.False(closing.Held || closing.Pressed);
        Assert.Equal("F[] S[J]", r.Run(1));
        Assert.Equal("F[J] S[J]", r.Run(1));
        Assert.False(closing.Held);
        r.Window.Release(Key.Escape);
        r.Window.Press(Key.Escape);
        r.Run(1);
        Assert.True(closing.Held);
        r.Window.Release(MouseButton.Left);
        r.Window.Press(MouseButton.Left);
        Assert.Equal("F[JD+] S[JD+]", r.Run(1));
    }

    [Test]
    public void AClosedMenuLeavesAFreeCursorFree()
    {
        var r = new Rig(before: r =>
        {
            r.Input.CaptureMouse = false;
            r.Input.MenuOpen = true;
        });
        r.Window.Press(MouseButton.Left);
        Assert.Equal("F[] S[]", r.Run(1));
        r.Input.MenuOpen = false;
        Assert.Equal("F[] S[]", r.Run(1)); // The click that closed it.
        r.Window.Release(MouseButton.Left);
        r.Run(1);
        r.Window.Press(MouseButton.Left);
        Assert.Equal("F[D+] S[D+]", r.Run(1));
        Assert.False(r.Window.MouseCaptured);
    }

    [Test]
    public void AMenuFromTheStartKeepsTheMouseFreeUntilItCloses()
    {
        var r = new Rig(before: r => r.Input.MenuOpen = true);
        r.Run(1);
        Assert.False(r.Window.MouseCaptured);
        r.Input.CaptureMouse = false;
        r.Input.CaptureMouse = true;
        Assert.False(r.Window.MouseCaptured);
        r.Input.MenuOpen = false;
        Assert.True(r.Window.MouseCaptured);

        // Without focus the mouse waits for a click.
        r.Input.MenuOpen = true;
        r.Window.SetFocus(false);
        r.Run(1);
        r.Input.MenuOpen = false;
        r.Window.SetFocus(true);
        r.Run(1);
        Assert.False(r.Window.MouseCaptured);
        r.Window.Tap(MouseButton.Left);
        r.Run(1);
        Assert.True(r.Window.MouseCaptured);
    }

    [Test]
    public void EscapeDoesNotQuitWhileAMenuIsOpen()
    {
        var r = new Rig();
        InputAction menu = r.Input.BindAlways(Key.Escape);
        r.Run(1);
        r.Window.Tap(Key.Escape);
        r.InFrame = () => Assert.False(menu.Pressed); // It freed the mouse.
        r.Run(1);
        r.Input.MenuOpen = true;
        r.Window.Tap(Key.Escape);
        r.InFrame = () => Assert.True(menu.Pressed);
        r.Run(1);
        Assert.False(r.Ended);
    }

    [Test]
    public void BindAlwaysNeedsFocusAndIsSeenByOneStep()
    {
        var r = new Rig(escapeQuits: false);
        InputAction help = r.Input.BindAlways(Key.F1, MouseButton.Right);
        r.Input.MenuOpen = true;
        string seen = "";
        void Look() => seen += help.Pressed ? "+" : help.Held ? "h" : "-";
        r.Window.Tap(Key.F1);
        r.InFrame = Look;
        r.Run(0.5);
        r.InFrame = Look;
        r.InStep = () =>
        {
            Look();
            r.InStep = Look;
        };
        r.Run(1);
        r.InStep = Look;
        r.Run(1);
        Assert.Equal("+-+-", seen);

        r.Window.SetFocus(false);
        r.Window.Press(Key.F1);
        r.Run(1);
        Assert.False(help.Held || help.Pressed);
        r.Window.SetFocus(true);
        r.Window.Press(MouseButton.Right); // The click that brings the focus.
        r.Window.Release(Key.F1);
        r.Run(1);
        Assert.False(help.Held || help.Pressed);
    }

    [Test]
    public void TextInputMutesKeysThatTypeACharacter()
    {
        var r = new Rig(escapeQuits: false);
        r.Run(1);
        InputAction e = r.Input.Bind(Key.E), bag = r.Input.BindAlways(Key.E, Key.Space, Key.D9, Key.Minus, Key.Backtick, Key.Numpad0, Key.NumpadAdd, Key.IntlBackslash);
        InputAction escape = r.Input.BindAlways(Key.Escape), forward = r.Input.Bind(Key.Up);
        r.Window.Press(Key.E);
        r.InFrame = () =>
        {
            Assert.True(e.Pressed && bag.Pressed);
            r.Input.TextInput = true; // The game opens its chat.
            Assert.False(e.Pressed || e.Held || bag.Pressed);
        };
        r.InStep = () => Assert.False(e.Pressed || bag.Held);
        r.Run(1);
        foreach (Key key in new[] { Key.Space, Key.D9, Key.Minus, Key.Backtick, Key.Numpad0, Key.NumpadAdd, Key.IntlBackslash, Key.Escape, Key.Up })
        {
            r.Window.Press(key);
        }

        r.Run(1);
        Assert.False(e.Held || bag.Held || bag.Pressed);
        Assert.True(escape.Pressed && forward.Pressed && forward.Held);
        r.Input.TextInput = false;
        r.Run(1);
        Assert.True(e.Held && !e.Pressed);
    }

    [Test]
    public void TheWheelNeedsFocus()
    {
        var r = new Rig();
        r.Window.Scroll(-1.5);
        r.Run(1);
        Assert.Equal(-1.5, r.Input.Wheel);
        r.Run(1);
        Assert.Equal(0.0, r.Input.Wheel);
        r.Window.SetFocus(false);
        r.Window.Scroll(1);
        r.Run(1);
        Assert.Equal(0.0, r.Input.Wheel);
    }

    [Test]
    public void AnUnattendedRunHasNoInput()
    {
        var r = new Rig(seconds: 60);
        r.Window.Press(Key.Space);
        r.Window.Press(MouseButton.Left);
        r.Window.Press(Key.Escape);
        r.Window.Move(1, 1);
        Assert.Equal("F[] S[]", r.Run(1));
        r.Input.CaptureMouse = false;
        Assert.Equal("F[] S[]", r.Run(1));
        r.Input.CaptureMouse = true;
        Assert.Equal("F[] S[]", r.Run(1));
        InputAction always = r.Input.BindAlways(Key.Space);
        r.Input.MenuOpen = true;
        r.Input.MenuOpen = false;
        r.Window.Scroll(1);
        r.Window.Tap(Key.Space);
        r.Run(1);
        Assert.False(always.Held || always.Pressed);
        Assert.Equal(0.0, r.Input.Wheel);
        Assert.False(r.Window.MouseCaptured || r.Ended);
    }

    [Test]
    public void BindingsMayHaveSeveralButtonsOrNone()
    {
        var r = new Rig();
        r.Run(1);
        InputAction any = r.Input.Bind(Key.W, MouseButton.Middle, Key.None), none = r.Input.Bind(), up = r.Input.Bind(Key.Up);
        r.Window.Press(MouseButton.Middle);
        r.Run(1);
        Assert.True(any.Held && any.Pressed);
        Assert.False(none.Held || none.Pressed);
        Assert.Equal(1.0, InputMap.Axis(any, up));
        r.Window.Press(Key.W);
        r.Window.Release(MouseButton.Middle);
        r.Window.Press(Key.Up);
        r.Run(1);
        Assert.True(any.Held);
        Assert.Equal(0.0, InputMap.Axis(any, up));
        Assert.Equal(-1.0, InputMap.Axis(none, up));
        r.Input.Rebind(any, Key.IntlBackslash);
        Assert.False(any.Held);
        r.Window.Press(Key.IntlBackslash); // The last key bit.
        r.Run(1);
        Assert.True(any.Held);
        Assert.Throws<ArgumentException>(() => new InputMap().Rebind(any, Key.A));
        Assert.Throws<ArgumentOutOfRangeException>(() => r.Input.Bind(Key.Count));
        Assert.Throws<ArgumentOutOfRangeException>(() => r.Input.Bind((MouseButton)5));
    }

    [Test]
    public void EveryButtonHasItsOwnBit()
    {
        var r = new Rig();
        r.Run(1);
        var actions = new InputAction[(int)Key.Count + 5];
        for (int i = 1; i < actions.Length; i++)
        {
            actions[i] = i < (int)Key.Count ? r.Input.Bind((Key)i) : r.Input.Bind((MouseButton)(i - (int)Key.Count));
        }

        for (int i = 1; i < actions.Length; i++)
        {
            if (i == (int)Key.Escape)
            {
                continue;
            }

            InputKey key = i < (int)Key.Count ? (Key)i : (MouseButton)(i - (int)Key.Count);
            r.Window.Press(key);
            r.Run(0);
            Assert.Equal(i, Array.FindIndex(actions, a => a is { Held: true }));
            Assert.Equal(i, Array.FindLastIndex(actions, a => a is { Held: true }));
            r.Window.Release(key);
        }
    }

    [Test]
    public void ActionsReadAsReleasedBeforeTheGameRuns()
    {
        var map = new InputMap();
        InputAction action = map.Bind(Key.A);
        map.CaptureMouse = false;
        map.CaptureMouse = true;
        Assert.False(action.Held || action.Pressed || map.MouseCaptured);
        Assert.Equal(0.0, map.LookX);
    }
}
