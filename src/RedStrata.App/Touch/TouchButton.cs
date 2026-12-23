using System;

namespace RedStrata.App.Touch;

/// <summary>
/// A rectangle in dp (density-independent pixels). In a <see cref="TouchButton"/>, <see cref="X"/> and <see cref="Y"/> are the distances from
/// the two edges of the safe area that meet in the anchor corner to the nearest edges of the button.
/// </summary>
public readonly record struct TouchRect(float X, float Y, float W, float H);

/// <summary>Corner of the safe area that a button keeps its distance to.</summary>
public enum TouchAnchor : byte
{
    BottomLeft,
    BottomRight,
    TopLeft,
    TopRight,
}

/// <summary>A button on the screen. It presses <see cref="Button"/>, so actions bound to that key or mouse button see it.</summary>
public sealed record TouchButton(string Label, InputButton Button, TouchAnchor Anchor, TouchRect Area)
{
    /// <summary>Layer of the HUD sprite atlas drawn instead of the label, or -1.</summary>
    public int Sprite { get; init; } = -1;

    /// <summary>A tap switches the button on and the next one off, for sprinting and sneaking.</summary>
    public bool Toggle { get; init; }

    /// <summary>Also shown and usable while <see cref="InputMap.MenuOpen"/>.</summary>
    public bool InMenu { get; init; }
}
