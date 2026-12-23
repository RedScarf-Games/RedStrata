using System;

namespace RedStrata.Platform;

/// <summary>
/// The graphics card or its driver was reset, and the window cannot make a new OpenGL context. Thrown by <see cref="IGameWindow.SwapBuffers"/>
/// and <see cref="IGameWindow.PumpEvents"/>.
/// The window itself still works, so the game can save and tell the player.
/// </summary>
public sealed class GraphicsLostException(string message) : Exception(message);
