// Measure builds only (RsMeasure=true): what a check of an app does on the device before it starts.
#if RS_MEASURE
using System;
using System.IO;
using RedStrata.Platform;

namespace RedStrata.Measurement;

internal static class CheckStart
{
    private const int GlSubpixelBits = 0x0D50;

    /// <summary>Removes the log of earlier runs, so that a script that waits for "selfcheck result" does not find an old one.</summary>
    public static void ClearLog(GamePlatform platform)
    {
        string path = Path.Combine(platform.DataDirectory, "logs", "stdout.log");
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Logs how finely the graphics card places corners. For checks without a game: it takes the one window of the session and closes it.
    /// </summary>
    public static void LogSubpixelBits(GamePlatform platform, Action<string> print)
    {
        using IGameWindow window = platform.CreateWindow(new GameWindowOptions { Title = "selfcheck" });
        var bits = new int[1];
        global::Android.Opengl.GLES20.GlGetIntegerv(GlSubpixelBits, bits, 0);
        print($"selfcheck gl: GL_SUBPIXEL_BITS={bits[0]}");
    }
}
#endif
