using System;
using System.Linq;
using RedStrata.Platform;
using RedStrata.Platform.Win32;
using RedStrata.Platform.Win32.Native;
using RedStrata.Testing;

namespace RedStrata.Platform.Win32.Tests;

public sealed class InputEventTests
{
    private const nint Repeated = 1 << 30;
    private readonly Win32InputEvents _events = new Win32InputEvents();

    private static nint At(int x, int y) => (nint)(((uint)(ushort)(short)y << 16) | (ushort)(short)x);

    private void Send(uint msg, nuint wParam = 0, nint lParam = 0, KeyModifiers modifiers = KeyModifiers.None) =>
        _events.Translate(msg, wParam, lParam, modifiers);

    private InputEvent[] Pump()
    {
        _events.BeginPump();
        _events.EndPump();
        return Ready();
    }

    private InputEvent[] Ready()
    {
        var buffer = new InputEvent[Win32InputEvents.Capacity + 10];
        return buffer[.._events.Read(buffer)];
    }

    [Test]
    public void KeepsMessageOrderAndMarksRepeats()
    {
        Send(Win32Const.WmMouseMove, 0, At(10, 20));
        Send(Win32Const.WmKeyDown, 'A');
        Send(Win32Const.WmChar, 'a');
        Send(Win32Const.WmKeyDown, 'A', Repeated);
        Send(Win32Const.WmChar, 'a', Repeated);
        Send(Win32Const.WmKeyUp, 'A', Repeated);
        Send(Win32Const.WmLButtonDown, 0, At(11, -5));
        Send(Win32Const.WmLButtonUp, 0, At(12, 21));
        Send(Win32Const.WmKillFocus);
        InputEvent[] e = Pump();
        Assert.SequenceEqual(
            [
                InputEventKind.MouseMove, InputEventKind.KeyDown, InputEventKind.Text, InputEventKind.KeyRepeat, InputEventKind.Text,
                InputEventKind.KeyUp, InputEventKind.MouseDown, InputEventKind.MouseUp, InputEventKind.FocusLost,
            ],
            e.Select(x => x.Kind));
        Assert.Equal(Key.A, e[1].Key);
        Assert.Equal('a', (char)e[2].CodePoint);
        Assert.Equal(Key.A, e[5].Key);
        Assert.Equal(11f, e[6].X);
        Assert.Equal(-5f, e[6].Y);
    }

    [Test]
    public void RepeatNeedsAKeyDownSeenHere()
    {
        // Held while the window gains focus, then again after a focus loss.
        Send(Win32Const.WmKeyDown, 'A', Repeated);
        Send(Win32Const.WmKeyDown, 'A', Repeated);
        Send(Win32Const.WmKillFocus);
        Send(Win32Const.WmKeyDown, 'A', Repeated);
        Send(Win32Const.WmKeyUp, 'A', Repeated);
        Send(Win32Const.WmKeyDown, 'A');
        Assert.SequenceEqual(
            [
                InputEventKind.KeyDown, InputEventKind.KeyRepeat, InputEventKind.FocusLost, InputEventKind.KeyDown, InputEventKind.KeyUp,
                InputEventKind.KeyDown,
            ],
            Pump().Select(x => x.Kind));

        // Main Enter held, number pad Enter pressed: a second press, not a repeat.
        Send(Win32Const.WmKeyDown, 0x0D);
        Send(Win32Const.WmKeyDown, 0x0D, 1 << 24);
        Assert.SequenceEqual([InputEventKind.KeyDown, InputEventKind.KeyDown], Pump().Select(x => x.Kind));
    }

    [Test]
    public void MouseUpNeedsAMouseDownSeenHere()
    {
        Send(Win32Const.WmLButtonUp);
        Send(Win32Const.WmRButtonDown);
        Send(Win32Const.WmLButtonUp);
        Send(Win32Const.WmRButtonUp);
        Send(Win32Const.WmRButtonUp);
        Send(Win32Const.WmMButtonDown);
        Send(Win32Const.WmKillFocus);
        Send(Win32Const.WmMButtonUp);
        Send(Win32Const.WmLButtonDown);
        _events.ReleaseButton(MouseButton.Left, KeyModifiers.None);
        Send(Win32Const.WmLButtonUp);
        InputEvent[] e = Pump();
        Assert.SequenceEqual(
            [
                InputEventKind.MouseDown, InputEventKind.MouseUp, InputEventKind.MouseDown, InputEventKind.FocusLost, InputEventKind.MouseDown,
                InputEventKind.MouseUp,
            ],
            e.Select(x => x.Kind));
        Assert.Equal(MouseButton.Right, e[1].Button);
    }

    [Test]
    public void EventsBelongToOnePump()
    {
        Send(Win32Const.WmKeyDown, 'A');
        Assert.True(_events.HasPending);
        Assert.Equal(0, Ready().Length);
        Assert.Equal(1, Pump().Length);
        Assert.Equal(1, Ready().Length);
        var one = new InputEvent[1];
        Send(Win32Const.WmKeyDown, 'B');
        Send(Win32Const.WmKeyDown, 'C');

        // While the next pump runs, a redraw callback must not see old events again.
        _events.BeginPump();
        Assert.Equal(0, Ready().Length);
        _events.EndPump();
        Assert.Equal(1, _events.Read(one));
        Assert.Equal(Key.B, one[0].Key);
        Assert.Equal(0, Pump().Length);
    }

    [Test]
    public void CombinesSurrogatePairsAndDropsLoneHalves()
    {
        foreach (int unit in new[] { 0xD83D, 0xDE00, 'x', 0xDE00, 0xD83D, 'y', 0xD83D, 0xD83D, 0xDE01, 0x416 })
        {
            Send(Win32Const.WmChar, (nuint)unit);
        }

        Assert.SequenceEqual([0x1F600, 'x', 'y', 0x1F601, 0x416], Pump().Select(x => x.CodePoint));

        // A pair may be split over two pumps, but not over a focus change.
        Send(Win32Const.WmChar, 0xD83D);
        Assert.Equal(0, Pump().Length);
        Send(Win32Const.WmChar, 0xDE00);
        Assert.Equal(0x1F600, Pump().Single().CodePoint);
        Send(Win32Const.WmChar, 0xD83D);
        Send(Win32Const.WmKillFocus);
        Send(Win32Const.WmChar, 0xDE00);
        Assert.Equal(InputEventKind.FocusLost, Pump().Single().Kind);
    }

    [Test]
    public void TextHasNoControlCharacters()
    {
        foreach (int unit in new[] { '\b', '\t', '\r', 0x1B, 0x03, 0x7F, 0x85, 0x110041 })
        {
            Send(Win32Const.WmChar, (nuint)unit);
        }

        Assert.Equal(0, Pump().Length);
    }

    [Test]
    public void CarriesModifiers()
    {
        Assert.Equal(KeyModifiers.None, Win32InputEvents.ToModifiers(0, 1, 1));
        Assert.Equal(KeyModifiers.Shift, Win32InputEvents.ToModifiers(-128, 0, 0));
        Assert.Equal(KeyModifiers.Control | KeyModifiers.Alt, Win32InputEvents.ToModifiers(0, short.MinValue, -127));
        const KeyModifiers Both = KeyModifiers.Control | KeyModifiers.Shift;
        Send(Win32Const.WmKeyDown, 'S', 0, Both);
        Send(Win32Const.WmSysKeyDown, 0x70, 0, KeyModifiers.Alt);
        Send(Win32Const.WmLButtonDown, 0, 0, Both);
        Send(Win32Const.WmMouseWheel, 0, 0, Both);
        InputEvent[] e = Pump();
        Assert.SequenceEqual([Both, KeyModifiers.Alt, Both, Both], e.Select(x => x.Modifiers));
        Assert.Equal(Key.F1, e[1].Key);
    }

    [Test]
    public void WheelUsesNotchesAndClientCoordinates()
    {
        _events.Translate(Win32Const.WmMouseWheel, unchecked((nuint)(uint)(-60 << 16)), At(-100, 250), KeyModifiers.None, new POINT { X = -300, Y = 200 });
        InputEvent e = Pump().Single();
        Assert.Equal(-0.5f, e.Wheel);
        Assert.Equal(200f, e.X);
        Assert.Equal(50f, e.Y);
    }

    [Test]
    public void UnknownKeysAndRepeatedPositionsGiveNoEvent()
    {
        Send(Win32Const.WmKeyDown, 0x5B);
        Send(Win32Const.WmMouseMove, 0, At(1, 2));
        Send(Win32Const.WmMouseMove, 0, At(1, 2));
        Send(Win32Const.WmMouseLeave);
        Send(Win32Const.WmMouseMove, 0, At(1, 2));
        Assert.SequenceEqual([1f, -1f, 1f], Pump().Select(x => x.X));
    }

    [Test]
    public void OverflowMergesMovesAndKeepsEverythingElse()
    {
        for (int i = 0; i < 1000; i++)
        {
            Send(Win32Const.WmMouseMove, 0, At(i, 0));
            if (i % 10 == 0)
            {
                Send(Win32Const.WmKeyDown, (nuint)('A' + i / 10 % 26));
            }
        }

        Assert.True(_events.HasRoom);
        InputEvent[] e = Pump();
        Assert.Equal(Win32InputEvents.Capacity, e.Length);
        Assert.SequenceEqual(Enumerable.Range(0, 100).Select(i => Key.A + i % 26), e.Where(x => x.Kind == InputEventKind.KeyDown).Select(x => x.Key));
        float[] moves = e.Where(x => x.Kind == InputEventKind.MouseMove).Select(x => x.X).ToArray();
        Assert.SequenceEqual(moves.Order(), moves);
        Assert.Equal(999f, moves[^1]);
    }

    [Test]
    public void FullListAsksThePumpToStopAndNeverDropsFocusLost()
    {
        for (int i = 0; i < Win32InputEvents.Capacity; i++)
        {
            Assert.True(_events.HasRoom);
            Send(Win32Const.WmChar, 'x');
        }

        Assert.False(_events.HasRoom);
        Send(Win32Const.WmChar, 'y');
        Send(Win32Const.WmKillFocus);
        InputEvent[] e = Pump();
        Assert.Equal(Win32InputEvents.Capacity, e.Length);
        Assert.Equal(InputEventKind.FocusLost, e[^1].Kind);
        Assert.Equal('x', (char)e[^2].CodePoint);
        Assert.True(_events.HasRoom);
    }

    [Test]
    public void MapsEditorKeys()
    {
        (uint Vk, Key Key)[] keys =
        [
            (0x24, Key.Home), (0x23, Key.End), (0x21, Key.PageUp), (0x22, Key.PageDown), (0x2D, Key.Insert), (0xA5, Key.RightAlt),
            (0xBC, Key.Comma), (0xBE, Key.Period), (0xBF, Key.Slash), (0xBA, Key.Semicolon), (0xDE, Key.Quote), (0xDB, Key.LeftBracket),
            (0xDD, Key.RightBracket), (0xDC, Key.Backslash), (0xC0, Key.Backtick),
        ];
        foreach ((uint vk, Key key) in keys)
        {
            Assert.Equal(key, Win32GameWindow.MapKey(vk, 0));
        }

        Assert.Equal(Key.LeftAlt, Win32GameWindow.MapKey(0x12, 0));
        Assert.Equal(Key.RightAlt, Win32GameWindow.MapKey(0x12, 1 << 24));
    }
}
