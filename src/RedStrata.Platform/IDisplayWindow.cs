using System.Collections.Generic;

namespace RedStrata.Platform;

/// <summary>How a window uses its monitor.</summary>
public enum WindowMode : byte
{
    /// <summary>With a frame, in the size the user chose.</summary>
    Windowed,

    /// <summary>Without a frame and as large as the monitor. The display mode does not change.</summary>
    Borderless,
}

/// <summary>
/// A connected monitor. <see cref="Id"/> can be stored in settings; it may name nothing after the monitors were changed. The size is in
/// pixels, <see cref="RefreshRate"/> in hertz, 0 when it is not known.
/// </summary>
public readonly record struct DisplayInfo(string Id, string Name, int Width, int Height, int RefreshRate, bool Primary);

/// <summary>A desktop window with the display options of a settings screen.</summary>
public interface IDisplayWindow : IGameWindow
{
    /// <summary>The monitors, the primary one first. Asks the system on every call, so do not call it every frame.</summary>
    IReadOnlyList<DisplayInfo> GetDisplays();

    /// <summary><see cref="DisplayInfo.Id"/> of the monitor that shows most of the window.</summary>
    string DisplayId { get; }

    WindowMode Mode { get; }

    /// <summary>
    /// Changes the mode and, with <paramref name="displayId"/>, the monitor. Null keeps the monitor, an unknown id means the primary one.
    /// Going back to <see cref="WindowMode.Windowed"/> restores the earlier size. The new size counts from this call on. Do not call it while a
    /// frame is drawn.
    /// </summary>
    void SetMode(WindowMode mode, string? displayId = null);

    /// <summary>Synchronises buffer swaps with the display refresh. Starts as <see cref="GameWindowOptions.VSync"/>.</summary>
    bool VSync { get; set; }
}
