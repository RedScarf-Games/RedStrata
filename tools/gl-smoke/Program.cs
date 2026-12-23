using System;
using System.Globalization;
using System.Runtime.InteropServices;
using RedStrata.Platform;
using RedStrata.Platform.Win32;

namespace RedStrata.Tools.GlSmoke;

/// <summary>Opens a window, prints the OpenGL version and renderer, animates the clear colour, then exits.</summary>
internal static class Program
{
    private const uint GlRenderer = 0x1F01;
    private const uint GlVersion = 0x1F02;
    private const uint GlColorBufferBit = 0x00004000;

    private static unsafe int Main(string[] args)
    {
        double seconds = 2.0;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--seconds" && i + 1 < args.Length
                && double.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
                && parsed >= 0)
            {
                seconds = parsed;
                i++;
            }
            else
            {
                Console.Error.WriteLine("usage: gl-smoke [--seconds N]");
                return 2;
            }
        }

        using IGameWindow window = Win32GameWindow.Create(new GameWindowOptions
        {
            Title = "RedStrata GL smoke",
            Width = 640,
            Height = 360,
            VSync = true,
        });

        nint pGetString = window.GetProcAddress("glGetString");
        nint pClearColor = window.GetProcAddress("glClearColor");
        nint pClear = window.GetProcAddress("glClear");
        nint pViewport = window.GetProcAddress("glViewport");
        if (pGetString == 0 || pClearColor == 0 || pClear == 0 || pViewport == 0)
        {
            Console.Error.WriteLine("gl-smoke: a required OpenGL function is missing.");
            return 1;
        }

        var getString = (delegate* unmanaged<uint, byte*>)pGetString;
        var clearColor = (delegate* unmanaged<float, float, float, float, void>)pClearColor;
        var clear = (delegate* unmanaged<uint, void>)pClear;
        var viewport = (delegate* unmanaged<int, int, int, int, void>)pViewport;

        Console.WriteLine("GL_VERSION: " + Marshal.PtrToStringAnsi((nint)getString(GlVersion)));
        Console.WriteLine("GL_RENDERER: " + Marshal.PtrToStringAnsi((nint)getString(GlRenderer)));

        double start = window.TimeSeconds;
        while (!window.CloseRequested && window.TimeSeconds - start < seconds)
        {
            window.PumpEvents();
            double t = window.TimeSeconds - start;
            viewport(0, 0, window.Width, window.Height);
            clearColor(
                (float)(0.5 + 0.5 * Math.Sin(t)),
                (float)(0.5 + 0.5 * Math.Sin(t * 0.7 + 2.0)),
                (float)(0.5 + 0.5 * Math.Sin(t * 1.3 + 4.0)),
                1f);
            clear(GlColorBufferBit);
            window.SwapBuffers();
        }

        return 0;
    }
}
