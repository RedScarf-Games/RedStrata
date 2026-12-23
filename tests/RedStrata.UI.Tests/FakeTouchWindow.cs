using System;
using System.Collections.Generic;
using RedStrata.Platform;

namespace RedStrata.UI.Tests;

/// <summary>A phone: 1080 pixels high at 2.625 pixels per dp, which are 411 dp. The mouse always reports a click, which nothing may use.</summary>
internal sealed class FakeTouchWindow : ITouchWindow
{
    private readonly List<TouchPoint> _touches = new();
    private readonly TouchPoint[] _reported = new TouchPoint[10];

    public HashSet<Key> Hit { get; } = new();

    public string Typed { get; set; } = "";

    public int Width { get; set; } = 2400;

    public int Height { get; set; } = 1080;

    public float Density { get; set; } = 2.625f;

    public SafeInsets SafeArea { get; set; }

    public float KeyboardInset { get; set; }

    public bool TextInputActive { get; set; }

    public bool CloseRequested => false;

    public bool Focused { get; set; } = true;

    public bool MouseCaptured { get; set; } = true;

    public (double X, double Y) MouseDelta => default;

    public (double X, double Y) MousePosition => (50, 50);

    public double WheelDelta => 0;

    public double TimeSeconds => 0;

    public ReadOnlySpan<TouchPoint> Touches
    {
        get
        {
            _touches.CopyTo(_reported);
            return _reported.AsSpan(0, _touches.Count);
        }
    }

    public void Begin(int id, float x, float y) => _touches.Add(new TouchPoint(id, TouchPhase.Began, x, y, x, y, 0, false));

    public void Move(int id, float x, float y) => Change(id, t => t with { X = x, Y = y });

    public void End(int id, bool cancelled = false) => Change(id, t => t with { Phase = cancelled ? TouchPhase.Cancelled : TouchPhase.Ended });

    public void ClaimTouch(int id) => Change(id, t => t with { Claimed = true });

    /// <summary>Forgets lifted fingers, as a pump does.</summary>
    public void PumpEvents()
    {
        _touches.RemoveAll(static t => t.Phase is TouchPhase.Ended or TouchPhase.Cancelled);
        for (int i = 0; i < _touches.Count; i++)
        {
            _touches[i] = _touches[i] with { Phase = TouchPhase.Held };
        }

        Hit.Clear();
        Typed = "";
    }

    public void SwapBuffers()
    {
    }

    public void SetTitle(string title)
    {
    }

    public bool IsKeyDown(Key key) => false;

    public bool WasKeyPressed(Key key) => Hit.Contains(key);

    public bool IsMouseDown(MouseButton button) => true;

    public bool WasMousePressed(MouseButton button) => true;

    public int ReadTypedChars(Span<char> output)
    {
        int count = Math.Min(output.Length, Typed.Length);
        Typed.AsSpan(0, count).CopyTo(output);
        return count;
    }

    public IntPtr GetProcAddress(string name) => 0;

    public void Dispose()
    {
    }

    private void Change(int id, Func<TouchPoint, TouchPoint> change)
    {
        int i = _touches.FindIndex(t => t.Id == id);
        _touches[i] = change(_touches[i]);
    }
}
