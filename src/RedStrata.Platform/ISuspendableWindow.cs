namespace RedStrata.Platform;

/// <summary>How hot the device is.</summary>
public enum ThermalLevel : byte
{
    None,
    Light,
    Moderate,

    /// <summary>The system slows the device down.</summary>
    Severe,

    /// <summary>The device may switch off soon.</summary>
    Critical,
}

/// <summary>
/// What the system does to a running game. The window calls it on its own thread from inside <see cref="IGameWindow.PumpEvents"/>. The methods must
/// not throw, because native code may be the caller, and must not pump or swap.
/// </summary>
public interface IWindowLifecycle
{
    /// <summary>
    /// Save now: the process may be killed after this returns. On Android the game leaves the screen; on Windows the user logs off, the
    /// computer shuts down or goes to sleep. Do not use OpenGL. Not called again before <see cref="Resumed"/>, but closing the window may
    /// follow without it.
    /// </summary>
    void Suspending();

    /// <summary>The game goes on: it is on the screen again, the computer woke up or the shutdown was cancelled.</summary>
    void Resumed();

    /// <summary>The system is short of memory. Critical: it ends processes to get some.</summary>
    void MemoryLow(bool critical);

    /// <summary>
    /// The OpenGL context was lost and a new one is current. All object names of the old one are gone. During a suspension it comes before
    /// <see cref="Resumed"/>.
    /// </summary>
    void GraphicsReset();
}

/// <summary>
/// A game window that reports <see cref="IWindowLifecycle"/> events. Where a suspended process does not run at all, <see cref="IGameWindow.PumpEvents"/>
/// blocks for that time and <see cref="IGameWindow.TimeSeconds"/> stands still.
/// </summary>
public interface ISuspendableWindow : IGameWindow
{
    /// <summary>Receives the events. While it is null they are dropped.</summary>
    IWindowLifecycle? Lifecycle { get; set; }

    /// <summary><see cref="ThermalLevel.None"/> where the platform does not tell.</summary>
    ThermalLevel Thermal { get; }

    /// <summary>
    /// Upper limit for frames per second, kept by <see cref="IGameWindow.SwapBuffers"/>. 0: the display rate. It holds on average: a frame may
    /// come early to make up for a late one, but never more than one, so n frames take at least n - 2 times the length of one.
    /// </summary>
    int MaxFrameRate { get; set; }
}
