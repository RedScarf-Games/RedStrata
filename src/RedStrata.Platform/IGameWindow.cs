using System;

namespace RedStrata.Platform;

/// <summary>Keys the engine reads. Values are platform independent; each platform maps its scan codes to them.</summary>
public enum Key
{
    /// <summary>No key.</summary>
    None = 0,
    A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
    D0, D1, D2, D3, D4, D5, D6, D7, D8, D9,
    Space, Escape, Enter, Tab, Backspace, LeftShift, RightShift, LeftControl, RightControl, LeftAlt,
    Up, Down, Left, Right, F1, F2, F3, F4, F5, F11,
    Delete, Minus, Equals, F6, F7, F8, F9, F10, F12,
    Home, End, PageUp, PageDown, Insert, RightAlt, Comma, Period, Slash, Semicolon, Quote, LeftBracket, RightBracket, Backslash, Backtick,
    Numpad0, Numpad1, Numpad2, Numpad3, Numpad4, Numpad5, Numpad6, Numpad7, Numpad8, Numpad9,
    NumpadDecimal, NumpadDivide, NumpadMultiply, NumpadSubtract, NumpadAdd, NumpadEnter,

    /// <summary>The key between the left Shift key and Z on ISO keyboards.</summary>
    IntlBackslash,

    /// <summary>Number of key values; not a key.</summary>
    Count,
}

/// <summary>Mouse buttons.</summary>
public enum MouseButton
{
    /// <summary>Primary button.</summary>
    Left = 0,

    /// <summary>Secondary button.</summary>
    Right = 1,

    /// <summary>Wheel button.</summary>
    Middle = 2,

    /// <summary>Side button that goes back in a browser.</summary>
    Back = 3,

    /// <summary>Side button that goes forward in a browser.</summary>
    Forward = 4,
}

/// <summary>Kind of OpenGL context.</summary>
public enum GraphicsProfile : byte
{
    /// <summary>OpenGL 3.3 core.</summary>
    Desktop33,

    /// <summary>OpenGL ES 3.0.</summary>
    Es30,
}

/// <summary>Creation options for a game window.</summary>
public sealed record GameWindowOptions
{
    /// <summary>Window title.</summary>
    public string Title { get; init; } = "RedStrata";

    /// <summary>Client area width in pixels.</summary>
    public int Width { get; init; } = 1280;

    /// <summary>Client area height in pixels.</summary>
    public int Height { get; init; } = 720;

    /// <summary>Synchronise buffer swaps with the display refresh.</summary>
    public bool VSync { get; init; } = true;

    /// <summary>Context to create. Mobile windows always use <see cref="GraphicsProfile.Es30"/>.</summary>
    public GraphicsProfile Profile { get; init; } = GraphicsProfile.Desktop33;

    /// <summary>Request a debug OpenGL context.</summary>
    public bool DebugContext { get; init; }

    /// <summary>
    /// The window is never shown: it is not on the screen or in the taskbar, does not take the focus, cannot be maximised and leaves the
    /// cursor alone. OpenGL, reading pixels and posted input work as usual, and the client area may be larger than the screen. With
    /// <see cref="VSync"/> a swap waits so that about 60 frames a second are drawn. For tests and unattended runs.
    /// </summary>
    public bool Hidden { get; init; }
}

/// <summary>
/// A window with an OpenGL context current on the creating thread, plus per-frame input.
/// Call <see cref="PumpEvents"/> once per frame, read input, render, then <see cref="SwapBuffers"/>.
/// Input "pressed" and "released" edges and the mouse delta cover the period between the last two pumps.
/// What only some windows can do is in further interfaces that the same object implements: <see cref="IDesktopWindow"/>,
/// <see cref="IDisplayWindow"/>, <see cref="IGamepadWindow"/>, <see cref="ITouchWindow"/> and <see cref="ISuspendableWindow"/>.
/// </summary>
public interface IGameWindow : IDisposable
{
    /// <summary>Client area width in pixels (0 while minimised).</summary>
    int Width { get; }

    /// <summary>Client area height in pixels (0 while minimised).</summary>
    int Height { get; }

    /// <summary>True once the user or the system asked to close the window.</summary>
    bool CloseRequested { get; }

    /// <summary>True while the window has keyboard focus.</summary>
    bool Focused { get; }

    /// <summary>
    /// Processes pending OS events and updates input state. Throws <see cref="GraphicsLostException"/> when the graphics device
    /// is gone for good, for example after the return from the background.
    /// </summary>
    void PumpEvents();

    /// <summary>
    /// Presents the back buffer. Throws <see cref="GraphicsLostException"/> when the graphics device is gone for good.
    /// </summary>
    void SwapBuffers();

    /// <summary>Sets the window title.</summary>
    void SetTitle(string title);

    /// <summary>Hides the cursor, confines it to the window and switches the mouse to relative (raw) motion.</summary>
    bool MouseCaptured { get; set; }

    /// <summary>True while the key is held.</summary>
    bool IsKeyDown(Key key);

    /// <summary>True if the key went down since the previous pump.</summary>
    bool WasKeyPressed(Key key);

    /// <summary>True while the button is held.</summary>
    bool IsMouseDown(MouseButton button);

    /// <summary>True if the button went down since the previous pump.</summary>
    bool WasMousePressed(MouseButton button);

    /// <summary>Relative mouse motion in pixels (raw counts while captured) since the previous pump.</summary>
    (double X, double Y) MouseDelta { get; }

    /// <summary>
    /// Cursor position in client pixels, top-left origin. It lies outside the client area while the cursor does, (-1, -1) unless a button is
    /// held. Tracked from mouse-move messages; may be stale while the mouse is captured.
    /// </summary>
    (double X, double Y) MousePosition { get; }

    /// <summary>
    /// Copies characters typed during the last pump (at most 32; control characters other than backspace and carriage return are dropped).
    /// Returns the number of characters copied.
    /// </summary>
    int ReadTypedChars(Span<char> output);

    /// <summary>Wheel notches since the previous pump (positive away from the user).</summary>
    double WheelDelta { get; }

    /// <summary>Resolves an OpenGL function by name for the current context; <see cref="IntPtr.Zero"/> if unavailable.</summary>
    IntPtr GetProcAddress(string name);

    /// <summary>Seconds since window creation, from a monotonic clock.</summary>
    double TimeSeconds { get; }
}
