using System.Runtime.InteropServices;

namespace RedStrata.Platform.Win32.Native;

/// <summary>user32 imports.</summary>
internal static partial class User32
{
    [LibraryImport("user32.dll", EntryPoint = "RegisterClassExW", SetLastError = true)]
    internal static partial ushort RegisterClassExW(ref WNDCLASSEXW wc);

    [LibraryImport("user32.dll", EntryPoint = "UnregisterClassW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int UnregisterClassW(string className, nint instance);

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint CreateWindowExW(uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll", EntryPoint = "DestroyWindow", SetLastError = true)]
    internal static partial int DestroyWindow(nint hwnd);

    [LibraryImport("user32.dll", EntryPoint = "DefWindowProcW")]
    internal static partial nint DefWindowProcW(nint hwnd, uint msg, nuint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int MessageBoxW(nint owner, string text, string caption, uint type);

    [LibraryImport("user32.dll", EntryPoint = "ShowWindow")]
    internal static partial int ShowWindow(nint hwnd, int cmd);

    [LibraryImport("user32.dll", EntryPoint = "PeekMessageW")]
    internal static partial int PeekMessageW(ref MSG msg, nint hwnd, uint min, uint max, uint remove);

    [LibraryImport("user32.dll", EntryPoint = "TranslateMessage")]
    internal static partial int TranslateMessage(ref MSG msg);

    [LibraryImport("user32.dll", EntryPoint = "DispatchMessageW")]
    internal static partial nint DispatchMessageW(ref MSG msg);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    internal static partial nint GetWindowLongPtrW(nint hwnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    internal static partial nint SetWindowLongPtrW(nint hwnd, int index, nint value);

    [LibraryImport("user32.dll", EntryPoint = "AdjustWindowRect")]
    internal static partial int AdjustWindowRect(ref RECT rect, uint style, int menu);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowTextW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int SetWindowTextW(nint hwnd, string text);

    [LibraryImport("user32.dll", EntryPoint = "GetDC")]
    internal static partial nint GetDC(nint hwnd);

    [LibraryImport("user32.dll", EntryPoint = "ReleaseDC")]
    internal static partial int ReleaseDC(nint hwnd, nint hdc);

    [LibraryImport("user32.dll", EntryPoint = "GetClientRect")]
    internal static partial int GetClientRect(nint hwnd, ref RECT rect);

    [LibraryImport("user32.dll", EntryPoint = "ClientToScreen")]
    internal static partial int ClientToScreen(nint hwnd, ref POINT point);

    [LibraryImport("user32.dll", EntryPoint = "SetCursorPos")]
    internal static partial int SetCursorPos(int x, int y);

    [LibraryImport("user32.dll", EntryPoint = "ClipCursor")]
    internal static partial int ClipCursor(ref RECT rect);

    [LibraryImport("user32.dll", EntryPoint = "ClipCursor")]
    internal static partial int ClipCursorRelease(nint rectOrNull);

    [LibraryImport("user32.dll", EntryPoint = "SetCursor")]
    internal static partial nint SetCursor(nint cursor);

    [LibraryImport("user32.dll", EntryPoint = "LoadCursorW", SetLastError = true)]
    internal static partial nint LoadCursorW(nint instance, nint name);

    [LibraryImport("user32.dll", EntryPoint = "SetProcessDpiAwarenessContext")]
    internal static partial int SetProcessDpiAwarenessContext(nint context);

    [LibraryImport("user32.dll", EntryPoint = "RegisterRawInputDevices", SetLastError = true)]
    internal static partial int RegisterRawInputDevices(ref RAWINPUTDEVICE device, uint count, uint size);

    [LibraryImport("user32.dll", EntryPoint = "GetRawInputData")]
    internal static partial uint GetRawInputData(nint rawInput, uint command, nint data, ref uint size, uint headerSize);

    [LibraryImport("user32.dll", EntryPoint = "GetSystemMetrics")]
    internal static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
    internal static partial uint MapVirtualKeyW(uint code, uint mapType);

    [LibraryImport("user32.dll", EntryPoint = "GetKeyState")]
    internal static partial short GetKeyState(int virtualKey);

    [LibraryImport("user32.dll", EntryPoint = "SetCapture")]
    internal static partial nint SetCapture(nint hwnd);

    [LibraryImport("user32.dll", EntryPoint = "ReleaseCapture")]
    internal static partial int ReleaseCapture();

    [LibraryImport("user32.dll", EntryPoint = "TrackMouseEvent")]
    internal static partial int TrackMouseEvent(ref TRACKMOUSEEVENT options);

    [LibraryImport("user32.dll", EntryPoint = "GetCursorPos")]
    internal static partial int GetCursorPos(ref POINT point);

    [LibraryImport("user32.dll", EntryPoint = "ScreenToClient")]
    internal static partial int ScreenToClient(nint hwnd, ref POINT point);

    [LibraryImport("user32.dll", EntryPoint = "WindowFromPoint")]
    internal static partial nint WindowFromPoint(POINT point);

    [LibraryImport("user32.dll", EntryPoint = "GetDpiForWindow")]
    internal static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll", EntryPoint = "AdjustWindowRectExForDpi")]
    internal static partial int AdjustWindowRectExForDpi(ref RECT rect, uint style, int menu, uint exStyle, uint dpi);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowPos")]
    internal static partial int SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "IsZoomed")]
    internal static partial int IsZoomed(nint hwnd);

    [LibraryImport("user32.dll", EntryPoint = "SetTimer")]
    internal static partial nuint SetTimer(nint hwnd, nuint id, uint milliseconds, nint callback);

    [LibraryImport("user32.dll", EntryPoint = "KillTimer")]
    internal static partial int KillTimer(nint hwnd, nuint id);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    internal static partial int PostMessageW(nint hwnd, uint msg, nuint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    internal static partial nint SendMessageW(nint hwnd, uint msg, nuint wParam, nint lParam);

    [LibraryImport("user32.dll", EntryPoint = "MsgWaitForMultipleObjectsEx")]
    internal static partial uint MsgWaitForMultipleObjectsEx(uint count, nint handles, uint milliseconds, uint wakeMask, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetGuiResources")]
    internal static partial uint GetGuiResources(nint process, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "OpenClipboard")]
    internal static partial int OpenClipboard(nint owner);

    [LibraryImport("user32.dll", EntryPoint = "CloseClipboard")]
    internal static partial int CloseClipboard();

    [LibraryImport("user32.dll", EntryPoint = "EmptyClipboard")]
    internal static partial int EmptyClipboard();

    [LibraryImport("user32.dll", EntryPoint = "CountClipboardFormats")]
    internal static partial int CountClipboardFormats();

    [LibraryImport("user32.dll", EntryPoint = "IsClipboardFormatAvailable")]
    internal static partial int IsClipboardFormatAvailable(uint format);

    [LibraryImport("user32.dll", EntryPoint = "GetClipboardData")]
    internal static partial nint GetClipboardData(uint format);

    [LibraryImport("user32.dll", EntryPoint = "SetClipboardData")]
    internal static partial nint SetClipboardData(uint format, nint memory);
}

/// <summary>gdi32 imports.</summary>
internal static partial class Gdi32
{
    [LibraryImport("gdi32.dll", EntryPoint = "ChoosePixelFormat", SetLastError = true)]
    internal static partial int ChoosePixelFormat(nint hdc, ref PIXELFORMATDESCRIPTOR descriptor);

    [LibraryImport("gdi32.dll", EntryPoint = "SetPixelFormat", SetLastError = true)]
    internal static partial int SetPixelFormat(nint hdc, int format, ref PIXELFORMATDESCRIPTOR descriptor);

    [LibraryImport("gdi32.dll", EntryPoint = "SwapBuffers", SetLastError = true)]
    internal static partial int SwapBuffers(nint hdc);
}

/// <summary>opengl32 imports (WGL).</summary>
internal static partial class OpenGL32
{
    [LibraryImport("opengl32.dll", EntryPoint = "wglCreateContext", SetLastError = true)]
    internal static partial nint wglCreateContext(nint hdc);

    [LibraryImport("opengl32.dll", EntryPoint = "wglMakeCurrent", SetLastError = true)]
    internal static partial int wglMakeCurrent(nint hdc, nint context);

    [LibraryImport("opengl32.dll", EntryPoint = "wglDeleteContext", SetLastError = true)]
    internal static partial int wglDeleteContext(nint context);

    [LibraryImport("opengl32.dll", EntryPoint = "wglGetProcAddress", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint wglGetProcAddress(string name);
}

/// <summary>kernel32 imports.</summary>
internal static partial class Kernel32
{
    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint GetModuleHandleW(string? moduleName);

    [LibraryImport("kernel32.dll", EntryPoint = "LoadLibraryW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint LoadLibraryW(string moduleName);

    [LibraryImport("kernel32.dll", EntryPoint = "FreeLibrary", SetLastError = true)]
    internal static partial int FreeLibrary(nint module);

    [LibraryImport("kernel32.dll", EntryPoint = "GetProcAddress", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint GetProcAddress(nint module, string name);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateEventW", SetLastError = true)]
    internal static partial nint CreateEventW(nint attributes, int manualReset, int initialState, nint name);

    [LibraryImport("kernel32.dll", EntryPoint = "WaitForSingleObject")]
    internal static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll", EntryPoint = "SetEvent")]
    internal static partial int SetEvent(nint handle);

    [LibraryImport("kernel32.dll", EntryPoint = "CloseHandle")]
    internal static partial int CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", EntryPoint = "GetCurrentProcess")]
    internal static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll", EntryPoint = "GlobalAlloc")]
    internal static partial nint GlobalAlloc(uint flags, nuint bytes);

    [LibraryImport("kernel32.dll", EntryPoint = "GlobalFree")]
    internal static partial nint GlobalFree(nint memory);

    [LibraryImport("kernel32.dll", EntryPoint = "GlobalLock")]
    internal static partial nint GlobalLock(nint memory);

    [LibraryImport("kernel32.dll", EntryPoint = "GlobalUnlock")]
    internal static partial int GlobalUnlock(nint memory);

    [LibraryImport("kernel32.dll", EntryPoint = "GlobalSize")]
    internal static partial nuint GlobalSize(nint memory);
}
