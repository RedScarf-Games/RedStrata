using System;
using System.Diagnostics;

namespace RedStrata.Platform.Mobile;

/// <summary>The window of a <see cref="MobileSession"/>. Game thread only.</summary>
internal sealed class MobileGameWindow(MobileSession session, bool vsync) : ITouchWindow, ISuspendableWindow
{
    private readonly TouchFrame _touches = new();
    private readonly char[] _typed = new char[InputInbox.CharsPerFrame];
    private readonly long _created = Stopwatch.GetTimestamp();
    private long _stoppedAt;
    private long _stoppedTicks;
    private int _typedCount;
    private UInt128 _down;
    private UInt128 _pressed;
    private bool _textInput;
    private int _maxFrameRate;
    private IWindowLifecycle? _lifecycle;

    public int Width { get; private set; }

    public int Height { get; private set; }

    public bool CloseRequested { get; set; }

    public bool Focused { get; set; }

    public bool MouseCaptured { get; set; }

    public (double X, double Y) MouseDelta => default;

    public (double X, double Y) MousePosition => default;

    public double WheelDelta => 0;

    public float Density { get; set; } = 1;

    public SafeInsets SafeArea { get; set; }

    public float KeyboardInset { get; set; }

    public ThermalLevel Thermal { get; set; }

    /// <summary>Setting it back to null releases the surface.</summary>
    public IWindowLifecycle? Lifecycle
    {
        get => _lifecycle;
        set
        {
            bool removed = _lifecycle is not null && value is null;
            _lifecycle = value;
            if (removed)
            {
                session.LifecycleRemoved();
            }
        }
    }

    public bool VSync => vsync;

    public int MaxFrameRate
    {
        get => _maxFrameRate;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _maxFrameRate = value;
        }
    }

    public ReadOnlySpan<TouchPoint> Touches => _touches.Touches;

    public bool TextInputActive
    {
        get => _textInput;
        set
        {
            if (_textInput != value)
            {
                _textInput = value;
                session.RaiseTextInputChanged(value);
            }
        }
    }

    public double TimeSeconds
    {
        get
        {
            long now = _stoppedAt != 0 ? _stoppedAt : Stopwatch.GetTimestamp();
            return (now - _created - _stoppedTicks) / (double)Stopwatch.Frequency;
        }
    }

    public void PumpEvents() => session.Pump(this);

    public void SwapBuffers() => session.Swap(this);

    public void SetTitle(string title) => ArgumentNullException.ThrowIfNull(title);

    public bool IsKeyDown(Key key) => Has(_down, key);

    public bool WasKeyPressed(Key key) => Has(_pressed, key);

    public bool IsMouseDown(MouseButton button) => false;

    public bool WasMousePressed(MouseButton button) => false;

    public void ClaimTouch(int id) => _touches.Claim(id);

    public int ReadTypedChars(Span<char> output)
    {
        int count = Math.Min(_typedCount, output.Length);
        _typed.AsSpan(0, count).CopyTo(output);
        return count;
    }

    public nint GetProcAddress(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return session.GetProcAddress(name);
    }

    public void Dispose() => session.NotifyEnded();

    public void SetSize(int width, int height)
    {
        Width = width;
        Height = height;
    }

    public void StopClock()
    {
        if (_stoppedAt == 0)
        {
            _stoppedAt = Stopwatch.GetTimestamp();
        }
    }

    public void StartClock()
    {
        if (_stoppedAt != 0)
        {
            _stoppedTicks += Stopwatch.GetTimestamp() - _stoppedAt;
            _stoppedAt = 0;
        }
    }

    /// <summary>The system closed the keyboard, so there is nothing to tell it.</summary>
    public void ForgetTextInput() => _textInput = false;

    /// <summary>Takes the input of the next frame. The caller holds the session lock.</summary>
    public void Read(InputInbox input)
    {
        input.TakeTouches(_touches, TimeSeconds);
        input.TakeKeys(out _down, out _pressed);
        _typedCount = input.TakeText(_typed);
    }

    private static bool Has(UInt128 keys, Key key) => key > Key.None && key < Key.Count && (keys & (UInt128.One << (int)key)) != 0;
}
