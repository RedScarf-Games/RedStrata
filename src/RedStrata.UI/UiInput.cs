using System;

namespace RedStrata.UI;

/// <summary>
/// What the player did since the last frame, with one pointer. <see cref="UiContext.BeginFrame(Platform.IGameWindow, double)"/> fills it from a
/// window; tests, touch screens and gamepads fill it themselves.
/// </summary>
public ref struct UiInput
{
    /// <summary>
    /// Nothing happened and there is no pointer. For runs without a player, where <see cref="UiContext.BeginFrame(Platform.IGameWindow, double)"/>
    /// would read the real mouse and keyboard. On a touch screen use <see cref="UiContext.BeginFrame(Platform.IGameWindow, double, bool)"/>
    /// instead, which keeps the size for fingers. The default value instead has a pointer in the top-left corner.
    /// </summary>
    public static UiInput None => new() { X = UiContext.Nowhere, Y = UiContext.Nowhere };

    /// <summary>The pointer, in window pixels from the top-left corner.</summary>
    public float X, Y;

    /// <summary>Notches, positive away from the player.</summary>
    public float Wheel;

    /// <summary>The left button or a finger is down. In the frame in which a finger is lifted, this is false and the position still counts.</summary>
    public bool Down;

    /// <summary>It went down.</summary>
    public bool Pressed;

    /// <summary>
    /// The pointer is a finger: it clicks when it is lifted without having moved, right clicks when it rests for 0.4 s, and can scroll. Also
    /// makes the UI big enough for fingers, by <see cref="Density"/>.
    /// </summary>
    public bool Touch;

    /// <summary>With <see cref="Touch"/>: there is no finger, or it was taken away and must not click.</summary>
    public bool TouchCancelled;

    /// <summary>With <see cref="Touch"/>: pixels per density-independent pixel (1 = 160 dpi). 0: unknown, the size of the UI does not change.</summary>
    public float Density;

    /// <summary>Pixels of the window that a soft keyboard covers from below.</summary>
    public float KeyboardInset;

    public bool RightPressed;

    public bool Shift;

    /// <summary>Escape, Android Back or a gamepad button that means "back".</summary>
    public bool Back;

    /// <summary>Typed characters in UTF-16; '\b' deletes the one before the caret. At most 256 are used.</summary>
    public ReadOnlySpan<char> Typed;

    /// <summary>Enter, or "Done" on a soft keyboard: the text field loses the focus after <see cref="Typed"/>.</summary>
    public bool Done;

    /// <summary>Editing keys of text fields.</summary>
    public bool Left, Right, Home, End, Delete, Paste;
}
