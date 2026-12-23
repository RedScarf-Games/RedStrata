namespace RedStrata.UI;

/// <summary>
/// Looks of the widgets. Colours are 0xAARRGGBB. Sprites are layers of the atlas given to <c>HudRenderer.SetSprites</c>, drawn as nine-slices;
/// -1 draws a flat rectangle, so no atlas is needed.
/// </summary>
public sealed record UiTheme
{
    /// <summary>Text size of widgets, and of text drawn with size 0, in units.</summary>
    public float TextSize { get; init; } = 16;

    /// <summary>Text drawn with colour 0.</summary>
    public uint Text { get; init; } = 0xfff2f2f2;

    /// <summary>Hints, disabled buttons.</summary>
    public uint TextDim { get; init; } = 0xffa6a6b3;

    /// <summary>What the player points at or edits, slider values.</summary>
    public uint Accent { get; init; } = 0xffffd140;

    public uint Panel { get; init; } = 0xf0262630;

    public uint Button { get; init; } = 0xff3c3c4a;

    public uint ButtonHover { get; init; } = 0xff50505f;

    /// <summary>The main button of a screen, the filled part of a slider.</summary>
    public uint Primary { get; init; } = 0xffd9a626;

    /// <summary>Text on <see cref="Primary"/>.</summary>
    public uint PrimaryText { get; init; } = 0xff1a1408;

    /// <summary>Background of text fields, slider tracks and tooltips.</summary>
    public uint Field { get; init; } = 0xff0f0f14;

    /// <summary>Drawn by <see cref="UiContext.Shade"/> over everything behind a screen.</summary>
    public uint Shade { get; init; } = 0xb0000000;

    public int PanelSprite { get; init; } = -1;

    /// <summary>A primary button draws it tinted with <see cref="Primary"/>.</summary>
    public int ButtonSprite { get; init; } = -1;

    public int ButtonHoverSprite { get; init; } = -1;
}
