using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RedStrata.Platform;

namespace RedStrata.App.Tests;

/// <summary>
/// A window with the rules of <see cref="IGameWindow"/>: what happens becomes visible at the next pump, and edges last until the pump after
/// it. Like the Windows one, it forgets held keys when it loses the focus. Its OpenGL knows only what a screenshot needs.
/// </summary>
internal unsafe class FakeWindow : ISuspendableWindow
{
    private readonly HashSet<InputKey> _down = new();
    private HashSet<InputKey> _pressed = new();
    private HashSet<InputKey> _nextPressed = new();
    private (double X, double Y) _nextDelta;
    private double _nextWheel;
    private bool _nextFocus = true;
    private bool _captured;
    private readonly Queue<Action<IWindowLifecycle>> _system = new();

    public List<string> Calls { get; set; } = new();

    public int Swaps { get; private set; }

    public int Pumps { get; private set; }

    public bool Disposed { get; private set; }

    /// <summary>Set before the window is used: whether it starts with the focus.</summary>
    public bool Focused { get; set; } = true;

    public int Width { get; set; } = 3;

    public int Height { get; set; } = 2;

    public bool CloseRequested { get; private set; }

    public bool CloseAtNextPump { get; set; }

    public bool HasGl { get; set; } = true;

    public double TimeSeconds { get; set; } = 100;

    /// <summary>Time that passes at every pump.</summary>
    public double PumpTime { get; set; }

    public (double X, double Y) MouseDelta { get; private set; }

    public (double X, double Y) MousePosition { get; private set; }

    /// <summary>Where the cursor is from the next pump on.</summary>
    public (double X, double Y) Cursor { get; set; }

    public double WheelDelta { get; private set; }

    public bool MouseCaptured
    {
        get => _captured;
        set
        {
            _captured = value;
            Calls.Add(value ? "capture" : "free");
        }
    }

    public void Press(InputKey key)
    {
        if (_down.Add(key))
        {
            _nextPressed.Add(key);
        }
    }

    public void Release(InputKey key) => _down.Remove(key);

    public void Tap(InputKey key)
    {
        Press(key);
        Release(key);
    }

    public void Move(double x, double y) => _nextDelta = (_nextDelta.X + x, _nextDelta.Y + y);

    public void Scroll(double notches) => _nextWheel += notches;

    public IWindowLifecycle? Lifecycle { get; set; }

    public ThermalLevel Thermal { get; set; }

    public int MaxFrameRate { get; set; }

    /// <summary>The system does something to the game; it arrives in the next pump. Dropped if nobody listens then.</summary>
    public void System(Action<IWindowLifecycle> what) => _system.Enqueue(what);

    public Exception? FailNextSwap { get; set; }

    public void SetFocus(bool focused)
    {
        _nextFocus = focused;
        if (!focused)
        {
            _down.Clear();
        }
    }

    public void StartWithoutFocus() => Focused = _nextFocus = false;

    public void PumpEvents()
    {
        Pumps++;
        TimeSeconds += PumpTime;
        Focused = _nextFocus;
        while (_system.TryDequeue(out Action<IWindowLifecycle>? what))
        {
            if (Lifecycle is { } lifecycle)
            {
                what(lifecycle);
            }
        }

        CloseRequested |= CloseAtNextPump;
        (_pressed, _nextPressed) = (_nextPressed, _pressed);
        _nextPressed.Clear();
        MousePosition = Cursor;
        MouseDelta = _nextDelta;
        _nextDelta = default;
        WheelDelta = _nextWheel;
        _nextWheel = 0;
    }

    public void SwapBuffers()
    {
        if (FailNextSwap is { } error)
        {
            throw error;
        }

        Swaps++;
        Calls.Add("swap");
    }

    public bool IsKeyDown(Key key) => _down.Contains(key);

    public bool WasKeyPressed(Key key) => _pressed.Contains(key);

    public bool IsMouseDown(MouseButton button) => _down.Contains(button);

    public bool WasMousePressed(MouseButton button) => _pressed.Contains(button);

    public void SetTitle(string title)
    {
    }

    public int ReadTypedChars(Span<char> output) => 0;

    public IntPtr GetProcAddress(string name) => !HasGl ? 0 : name switch
    {
        "glReadPixels" => (IntPtr)(delegate* unmanaged<int, int, int, int, uint, uint, void*, void>)&ReadPixels,
        "glGetIntegerv" => (IntPtr)(delegate* unmanaged<uint, int*, void>)&GetInteger,
        "glBindFramebuffer" => (IntPtr)(delegate* unmanaged<uint, uint, void>)&BindFramebuffer,
        _ => 0,
    };

    public void Dispose()
    {
        Disposed = true;
        Calls.Add("window");
    }

    /// <summary>Pixel (x, y), y from the bottom as in OpenGL, has the colour (x, y, 7, 99).</summary>
    [UnmanagedCallersOnly]
    private static void ReadPixels(int x, int y, int width, int height, uint format, uint type, void* pixels)
    {
        byte* p = (byte*)pixels;
        for (int i = 0; i < width * height; i++)
        {
            p[i * 4] = (byte)(i % width);
            p[i * 4 + 1] = (byte)(i / width);
            p[i * 4 + 2] = 7;
            p[i * 4 + 3] = 99;
        }
    }

    [UnmanagedCallersOnly]
    private static void GetInteger(uint name, int* value) => *value = 0;

    [UnmanagedCallersOnly]
    private static void BindFramebuffer(uint target, uint framebuffer)
    {
    }
}

/// <summary>A key or a mouse button.</summary>
internal readonly record struct InputKey(int Code)
{
    public static implicit operator InputKey(Key key) => new((int)key);

    public static implicit operator InputKey(MouseButton button) => new(-1 - (int)button);
}
