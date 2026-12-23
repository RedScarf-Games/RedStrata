using System;

namespace RedStrata.Platform;

/// <summary>State of a touch in one frame.</summary>
public enum TouchPhase : byte
{
    /// <summary>The finger came down since the previous frame.</summary>
    Began,
    Held,

    /// <summary>The finger was lifted. A touch stays in this phase for exactly one frame.</summary>
    Ended,

    /// <summary>The system took the touch away, for example for a gesture. It must not trigger anything. Lasts one frame.</summary>
    Cancelled,
}

/// <summary>
/// One finger. Positions are client pixels with a top-left origin. <see cref="StartTime"/> is a value of
/// <see cref="IGameWindow.TimeSeconds"/>. <see cref="Id"/> stays the same until the finger is lifted and is then used again.
/// </summary>
public readonly record struct TouchPoint(
    int Id, TouchPhase Phase, float X, float Y, float StartX, float StartY, double StartTime, bool Claimed);

/// <summary>Pixels at the edges of the window that a camera cutout, rounded corners or system gestures take.</summary>
public readonly record struct SafeInsets(float Left, float Top, float Right, float Bottom);

/// <summary>A game window on a touch screen. Its mouse members report nothing.</summary>
public interface ITouchWindow : IGameWindow
{
    /// <summary>
    /// The touches of the last pump, at most 10, oldest first. Valid until the next <see cref="IGameWindow.PumpEvents"/>. A tap that begins and
    /// ends between two pumps is <see cref="TouchPhase.Began"/> in one frame and <see cref="TouchPhase.Ended"/> in the next.
    /// </summary>
    ReadOnlySpan<TouchPoint> Touches { get; }

    /// <summary>
    /// Marks a touch as taken by the game controls. The UI skips it until the finger is lifted. An unknown id is ignored.
    /// </summary>
    void ClaimTouch(int id);

    /// <summary>Pixels per density-independent pixel (1 = 160 dpi).</summary>
    float Density { get; }

    /// <summary>Keep buttons and text inside. The world is drawn on the whole window.</summary>
    SafeInsets SafeArea { get; }

    /// <summary>Pixels that the soft keyboard covers from below, 0 while it is hidden.</summary>
    float KeyboardInset { get; }

    /// <summary>
    /// Shows or hides the soft keyboard. Its text arrives through <see cref="IGameWindow.ReadTypedChars"/>. Reads false once the player has
    /// closed the keyboard.
    /// </summary>
    bool TextInputActive { get; set; }
}
