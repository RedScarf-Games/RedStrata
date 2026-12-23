using System;

namespace RedStrata.Platform.Mobile;

/// <summary>Result of attaching or presenting a surface.</summary>
public enum SurfaceState : byte
{
    /// <summary>It worked.</summary>
    Ready,

    /// <summary>
    /// From <see cref="IMobileSurface.Attach"/>: attached and current, but the context is a new one and all objects of the old one are gone.
    /// From <see cref="IMobileSurface.Swap"/>: the context is gone. The window detaches, and the next Attach must create a new context.
    /// </summary>
    ContextLost,

    /// <summary>The surface cannot be used. After Attach nothing is attached; after Swap the window detaches.</summary>
    Failed,
}

/// <summary>
/// The OpenGL context and the surface it draws to: EGL on Android, a fake in tests. All members are called on the game thread.
/// </summary>
public interface IMobileSurface : IDisposable
{
    /// <summary>
    /// Creates the surface of the native window and makes the context current. Creates the context on first use. A context that replaces a lost
    /// one must be reported as <see cref="SurfaceState.ContextLost"/> by the next successful call, also if the call that created it returned
    /// <see cref="SurfaceState.Failed"/>: otherwise the game never restores its objects.
    /// </summary>
    SurfaceState Attach(nint nativeWindow, out int width, out int height);

    /// <summary>Drops the surface of the native window and keeps the context.</summary>
    void Detach();

    /// <summary>Presents the back buffer, waiting for <paramref name="interval"/> display refreshes (0: not at all).</summary>
    SurfaceState Swap(int interval);

    /// <summary>Resolves an OpenGL function; <see cref="IntPtr.Zero"/> if unavailable.</summary>
    nint GetProcAddress(string name);
}

/// <summary>
/// One change of one finger as the system reports it. <see cref="Id"/> is the number of the system. Positions are surface pixels.
/// <see cref="TouchPhase.Held"/> means moved.
/// </summary>
public readonly record struct TouchEvent(int Id, TouchPhase Phase, float X, float Y);
