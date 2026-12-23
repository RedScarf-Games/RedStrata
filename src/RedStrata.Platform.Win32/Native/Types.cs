using System;
using System.Runtime.InteropServices;

namespace RedStrata.Platform.Win32.Native;

/// <summary>Win32 RECT.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct RECT
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

/// <summary>Win32 POINT.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct POINT
{
    public int X;
    public int Y;
}

/// <summary>Win32 MSG (x64 layout).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MSG
{
    public nint Hwnd;
    public uint Message;
    public nuint WParam;
    public nint LParam;
    public uint Time;
    public POINT Pt;
    public uint Private;
}

/// <summary>Win32 WNDCLASSEXW.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WNDCLASSEXW
{
    public uint Size;
    public uint Style;
    public nint WndProc;
    public int ClsExtra;
    public int WndExtra;
    public nint Instance;
    public nint Icon;
    public nint Cursor;
    public nint Background;
    public nint MenuName;
    public nint ClassName;
    public nint IconSm;
}

/// <summary>Win32 RAWINPUTDEVICE.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct RAWINPUTDEVICE
{
    public ushort UsagePage;
    public ushort Usage;
    public uint Flags;
    public nint Target;
}

/// <summary>Win32 MINMAXINFO.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MINMAXINFO
{
    public POINT Reserved;
    public POINT MaxSize;
    public POINT MaxPosition;
    public POINT MinTrackSize;
    public POINT MaxTrackSize;
}

/// <summary>Win32 TRACKMOUSEEVENT.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct TRACKMOUSEEVENT
{
    public uint Size;
    public uint Flags;
    public nint Window;
    public uint HoverTime;
}

/// <summary>Win32 PIXELFORMATDESCRIPTOR (40 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PIXELFORMATDESCRIPTOR
{
    public ushort Size;
    public ushort Version;
    public uint Flags;
    public byte PixelType;
    public byte ColorBits;
    public byte RedBits;
    public byte RedShift;
    public byte GreenBits;
    public byte GreenShift;
    public byte BlueBits;
    public byte BlueShift;
    public byte AlphaBits;
    public byte AlphaShift;
    public byte AccumBits;
    public byte AccumRedBits;
    public byte AccumGreenBits;
    public byte AccumBlueBits;
    public byte AccumAlphaBits;
    public byte DepthBits;
    public byte StencilBits;
    public byte AuxBuffers;
    public byte LayerType;
    public byte Reserved;
    public uint LayerMask;
    public uint VisibleMask;
    public uint DamageMask;
}

/// <summary>Win32 and WGL constants used by the window.</summary>
internal static class Win32Const
{
    public const uint WmClose = 0x0010;
    public const uint WmQuit = 0x0012;
    public const uint WmSize = 0x0005;
    public const uint WmSetFocus = 0x0007;
    public const uint WmEndSession = 0x0016;
    public const uint WmDisplayChange = 0x007E;
    public const uint WmPowerBroadcast = 0x0218;
    public const uint WmKillFocus = 0x0008;
    public const uint WmSetCursor = 0x0020;
    public const uint WmGetMinMaxInfo = 0x0024;
    public const uint WmNcCreate = 0x0081;
    public const uint WmInput = 0x00FF;
    public const uint WmKeyDown = 0x0100;
    public const uint WmKeyUp = 0x0101;
    public const uint WmChar = 0x0102;
    public const uint WmSysKeyDown = 0x0104;
    public const uint WmSysKeyUp = 0x0105;
    public const uint WmSysCommand = 0x0112;
    public const uint WmTimer = 0x0113;
    public const uint WmMouseMove = 0x0200;
    public const uint WmLButtonDown = 0x0201;
    public const uint WmLButtonUp = 0x0202;
    public const uint WmRButtonDown = 0x0204;
    public const uint WmRButtonUp = 0x0205;
    public const uint WmMButtonDown = 0x0207;
    public const uint WmMButtonUp = 0x0208;
    public const uint WmMouseWheel = 0x020A;
    public const uint WmCaptureChanged = 0x0215;
    public const uint WmEnterSizeMove = 0x0231;
    public const uint WmExitSizeMove = 0x0232;
    public const uint WmMouseLeave = 0x02A3;
    public const uint WmDpiChanged = 0x02E0;

    /// <summary>Private message posted by <c>Wake</c> (WM_APP + 1).</summary>
    public const uint WmWake = 0x8001;

    public const nuint PbtApmSuspend = 4;
    public const nuint PbtApmResumeSuspend = 7;
    public const nuint PbtApmResumeAutomatic = 18;

    public const uint ScKeyMenu = 0xF100;
    public const int HtClient = 1;
    public const uint TmeLeave = 2;
    public const uint SwpNoSize = 0x0001;
    public const uint SwpNoMove = 0x0002;
    public const uint SwpFrameChanged = 0x0020;
    public const uint SwpNoZOrder = 0x0004;
    public const uint SwpNoActivate = 0x0010;
    public const int SwMaximize = 3;
    public const int SwRestore = 9;
    public const uint QsAllInput = 0x04FF;
    public const uint MwmoInputAvailable = 0x0004;
    public const int VkShift = 0x10;
    public const int VkControl = 0x11;
    public const int VkMenu = 0x12;

    public const uint MbIconError = 0x00000010;
    public const uint MbSetForeground = 0x00010000;
    public const int GwlpUserData = -21;
    public const int GwlStyle = -16;
    public const uint WsPopup = 0x80000000;
    public const uint SwHide = 0;
    public const uint WsOverlappedWindow = 0x00CF0000;
    public const uint WsExNoActivate = 0x08000000;
    public const int CwUseDefault = unchecked((int)0x80000000);
    public const uint CsOwnDc = 0x0020;
    public const int SwShow = 5;
    public const uint PmRemove = 0x0001;
    public const uint IdcArrow = 32512;
    public const uint IdcIBeam = 32513;
    public const uint IdcWait = 32514;
    public const uint IdcSizeWe = 32644;
    public const uint IdcSizeNs = 32645;
    public const uint IdcNo = 32648;
    public const uint IdcHand = 32649;
    public const uint SizeMinimized = 1;
    public const uint RidevRemove = 0x00000001;
    public const uint RidInput = 0x10000003;
    public const uint RimTypeMouse = 0;
    public const ushort MouseMoveAbsolute = 0x01;
    public const ushort MouseVirtualDesktop = 0x02;
    public const int SmCxScreen = 0;
    public const int SmCyScreen = 1;
    public const int SmCxVirtualScreen = 78;
    public const int SmCyVirtualScreen = 79;
    public const uint MapVkVscToVkEx = 3;
    public const uint VkRShift = 0xA1;
    public const int VkLShift = 0xA0;

    public const uint PfdDrawToWindow = 0x00000004;
    public const uint PfdSupportOpenGl = 0x00000020;
    public const uint PfdDoubleBuffer = 0x00000001;

    public const int WglContextMajorVersion = 0x2091;
    public const int WglContextMinorVersion = 0x2092;
    public const int WglContextFlags = 0x2094;
    public const int WglContextProfileMask = 0x9126;
    public const int WglContextCoreProfileBit = 0x0001;
    public const int WglContextDebugBit = 0x0001;
    public const int WglContextEs2ProfileBit = 0x0004;
    public const int WglContextResetNotificationStrategy = 0x8256;
    public const int WglLoseContextOnReset = 0x8252;

    public const int WglAcceleration = 0x2003;
    public const int WglFullAcceleration = 0x2027;
    public const int WglSupportOpenGl = 0x2010;
    public const int WglDoubleBuffer = 0x2011;
    public const int WglPixelType = 0x2013;
    public const int WglTypeRgba = 0x202B;
    public const int WglColorBits = 0x2014;
    public const int WglAlphaBits = 0x201B;
    public const int WglDepthBits = 0x2022;
    public const int WglStencilBits = 0x2023;
    public const int WglDrawToPbuffer = 0x202D;
}

/// <summary>Builds exceptions that carry the last Win32 error.</summary>
internal static class Win32Errors
{
    /// <summary>Creates an exception describing a failed Win32 operation.</summary>
    public static InvalidOperationException Fail(string operation) =>
        new InvalidOperationException($"{operation} failed (Win32 error {Marshal.GetLastPInvokeError()}).");
}
