using System.Runtime.InteropServices;

namespace RedStrata.Platform.Win32.Native;

/// <summary>DISPLAY_DEVICEW.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DISPLAY_DEVICEW
{
    public uint Size;
    public fixed char DeviceName[32];
    public fixed char DeviceString[128];
    public uint StateFlags;
    public fixed char DeviceId[128];
    public fixed char DeviceKey[128];
}

/// <summary>The part of DEVMODEW that describes a display.</summary>
[StructLayout(LayoutKind.Explicit, Size = 220)]
internal struct DEVMODEW
{
    [FieldOffset(68)] public ushort Size;
    [FieldOffset(76)] public int X;
    [FieldOffset(80)] public int Y;
    [FieldOffset(172)] public int Width;
    [FieldOffset(176)] public int Height;
    [FieldOffset(184)] public int Frequency;
}

/// <summary>MONITORINFOEXW.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct MONITORINFOEXW
{
    public uint Size;
    public RECT Monitor;
    public RECT Work;
    public uint Flags;
    public fixed char Device[32];
}

/// <summary>WINDOWPLACEMENT.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WINDOWPLACEMENT
{
    public uint Length;
    public uint Flags;
    public uint ShowCmd;
    public POINT MinPosition;
    public POINT MaxPosition;
    public RECT NormalPosition;
}

/// <summary>user32 imports for monitors and window placement.</summary>
internal static unsafe partial class Displays
{
    internal const uint AttachedToDesktop = 1;
    internal const uint PrimaryDevice = 4;
    internal const uint CurrentSettings = 0xFFFFFFFF;
    internal const uint DefaultToNearest = 2;

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplayDevicesW")]
    internal static partial int EnumDisplayDevicesW(char* device, uint index, DISPLAY_DEVICEW* display, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplaySettingsW")]
    internal static partial int EnumDisplaySettingsW(char* device, uint mode, DEVMODEW* settings);

    [LibraryImport("user32.dll", EntryPoint = "MonitorFromWindow")]
    internal static partial nint MonitorFromWindow(nint hwnd, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    internal static partial int GetMonitorInfoW(nint monitor, MONITORINFOEXW* info);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowRect")]
    internal static partial int GetWindowRect(nint hwnd, RECT* rect);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowPlacement")]
    internal static partial int GetWindowPlacement(nint hwnd, WINDOWPLACEMENT* placement);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowPlacement")]
    internal static partial int SetWindowPlacement(nint hwnd, WINDOWPLACEMENT* placement);
}
