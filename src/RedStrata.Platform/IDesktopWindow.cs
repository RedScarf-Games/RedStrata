using System;

namespace RedStrata.Platform;

/// <summary>Modifier keys held during an input event.</summary>
[Flags]
public enum KeyModifiers : byte
{
    None = 0,
    Shift = 1,
    Control = 2,
    Alt = 4,
}

/// <summary>Cursor images a desktop window can show.</summary>
public enum CursorShape : byte
{
    Arrow,
    Text,
    Hand,
    ResizeHorizontal,
    ResizeVertical,
    NotAllowed,
    Wait,
}

/// <summary>Kind of an <see cref="InputEvent"/>.</summary>
public enum InputEventKind : byte
{
    KeyDown,
    KeyRepeat,
    KeyUp,
    Text,
    MouseMove,
    MouseDown,
    MouseUp,
    Wheel,
    FocusLost,
}

/// <summary>
/// One ordered input event. Only the fields that belong to <see cref="Kind"/> are meaningful.
/// <see cref="X"/> and <see cref="Y"/> are client pixels with a top-left origin, <see cref="Wheel"/> is in notches
/// (positive away from the user) and <see cref="CodePoint"/> is a whole Unicode code point for text events.
/// </summary>
public readonly record struct InputEvent(
    InputEventKind Kind, Key Key, KeyModifiers Modifiers, MouseButton Button, float X, float Y, float Wheel, int CodePoint);

/// <summary>A game window with the extra services a desktop application needs.</summary>
public interface IDesktopWindow : IGameWindow
{
    /// <summary>Copies the ordered events of the last pump (at most 256, excess moves are merged). Returns the number copied.</summary>
    int ReadInputEvents(Span<InputEvent> output);

    /// <summary>Display scale of the monitor showing the window (1.0 = 96 DPI).</summary>
    double DpiScale { get; }

    /// <summary>True while the window is maximized.</summary>
    bool Maximized { get; set; }

    /// <summary>Smallest client size the user can resize the window to.</summary>
    void SetMinimumSize(int width, int height);

    /// <summary>Sets the cursor shown over the client area.</summary>
    void SetCursor(CursorShape shape);

    /// <summary>Clears <see cref="IGameWindow.CloseRequested"/>, e.g. after the unsaved-changes dialog.</summary>
    void CancelClose();

    /// <summary>Blocks until an event arrives, <see cref="Wake"/> is called or the timeout passes.</summary>
    void WaitEvents(TimeSpan timeout);

    /// <summary>Ends a pending <see cref="WaitEvents"/>. Callable from any thread.</summary>
    void Wake();

    /// <summary>Raised on the window thread during the OS resize or move loop.</summary>
    Action? RedrawRequested { get; set; }
}
