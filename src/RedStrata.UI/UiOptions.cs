using System;

namespace RedStrata.UI;

/// <summary>
/// How UI units turn into pixels. The scale is the largest one at which the design size fits into the window inside the safe area, rounded to
/// <see cref="ScaleStep"/>, times <see cref="UiContext.UserScale"/>. Rounding up leaves fewer units than the design size: with the default
/// options, a window 1000 pixels high has the scale 1.5 and 667 units. <see cref="TouchUnit"/> leaves even fewer on a phone: about 550. Lay out by <see cref="UiContext.Width"/> and <see cref="UiContext.Height"/>.
/// </summary>
public sealed record UiOptions
{
    /// <summary>Units that should fit into the width. 0: the width does not matter.</summary>
    public float DesignWidth { get; init => field = NotNegative(value, nameof(DesignWidth)); }

    /// <summary>Units that should fit into the height. 0: the height does not matter.</summary>
    public float DesignHeight { get; init => field = NotNegative(value, nameof(DesignHeight)); } = 720;

    /// <summary>The scale is rounded to the nearest multiple of this. 0: any scale, so the design size always fits.</summary>
    public float ScaleStep { get; init => field = NotNegative(value, nameof(ScaleStep)); } = 0.5f;

    /// <summary>The scale is never smaller, also if the design size does not fit then.</summary>
    public float MinScale { get; init => field = NotNegative(value, nameof(MinScale)); } = 1;

    /// <summary>
    /// Smallest size of a unit on a touch screen, in density-independent pixels; <see cref="UiContext.UserScale"/> still applies. A finger needs
    /// 48 of them, which is 64 units at the default. 0: like a desktop window.
    /// </summary>
    public float TouchUnit { get; init => field = NotNegative(value, nameof(TouchUnit)); } = 0.75f;

    private static float NotNegative(float value, string name) =>
        value >= 0 && float.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(name, value, "Must be finite and 0 or above.");
}
