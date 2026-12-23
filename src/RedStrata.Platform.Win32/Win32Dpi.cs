using System;
using RedStrata.Platform.Win32.Native;

namespace RedStrata.Platform.Win32;

/// <summary>DPI and window frame arithmetic.</summary>
internal static class Win32Dpi
{
    /// <summary>DPI of an unscaled display.</summary>
    internal const uint Default = 96;

    /// <summary>Display scale for a DPI value (1.0 = 96 DPI). Zero, which Windows returns for an invalid window, counts as unscaled.</summary>
    internal static double ToScale(uint dpi) => dpi == 0 ? 1.0 : dpi / (double)Default;

    /// <summary>DPI carried by WM_DPICHANGED (both words hold the same value).</summary>
    internal static uint FromMessage(nuint wParam) => (uint)(wParam & 0xFFFF);

    /// <summary>Converts a pixel length from one DPI to another, rounded to the nearest pixel.</summary>
    internal static int Rescale(int pixels, uint from, uint to) =>
        from == 0 || to == 0 || from == to ? pixels : (int)Math.Min(int.MaxValue, ((long)pixels * to + from / 2) / from);

    /// <summary>Outer window size that gives an overlapped window the requested client size.</summary>
    internal static POINT OuterSize(int clientWidth, int clientHeight, uint dpi)
    {
        var frame = new RECT { Right = clientWidth, Bottom = clientHeight };
        User32.AdjustWindowRectExForDpi(ref frame, Win32Const.WsOverlappedWindow, 0, 0, dpi == 0 ? Default : dpi);
        return new POINT { X = frame.Right - frame.Left, Y = frame.Bottom - frame.Top };
    }
}
