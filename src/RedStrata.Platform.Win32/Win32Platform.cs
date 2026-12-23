using System;
using System.Runtime.InteropServices;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.IO;
using RedStrata.Platform;
using RedStrata.Platform.Win32.Audio;
using RedStrata.Platform.Win32.Native;

namespace RedStrata.Platform.Win32;

/// <summary>Windows for a game: <c>return new MyGame().Run(Win32Platform.Create(), args);</c></summary>
public static class Win32Platform
{
    /// <summary>
    /// Assets are the files beside the program. An empty <paramref name="dataDirectory"/> keeps saves and logs relative to the working
    /// directory. Without a <paramref name="log"/> lines go to standard error.
    /// </summary>
    public static GamePlatform Create(string dataDirectory = "", ILogSink? log = null) => new()
    {
        Name = "windows",
        CreateWindow = Win32GameWindow.Create,
        CreateAudio = static (format, log) => WinMmAudioOutput.TryCreate(format, out WinMmAudioOutput? output, log) ? output : null,
        CreateFonts = static () => new Win32FontRasterizer(),
        Clipboard = new Win32Clipboard(),
        Assets = new ReadOnlyFolder(AppContext.BaseDirectory),
        DataDirectory = dataDirectory,
        Log = log,
        ShowError = ShowError,
        DeviceInfo = $"{Environment.ProcessorCount} threads, {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 20} MB, {RuntimeInformation.OSArchitecture}",
    };

    private static void ShowError(string title, string text) =>
        User32.MessageBoxW(0, text, title, Win32Const.MbIconError | Win32Const.MbSetForeground);
}
