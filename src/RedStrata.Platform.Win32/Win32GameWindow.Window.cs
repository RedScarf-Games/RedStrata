using System;
using System.Runtime.InteropServices;
using System.Threading;
using RedStrata.Platform.Win32.Native;

namespace RedStrata.Platform.Win32;

/// <summary>Window class registration, message handling and cursor capture.</summary>
public sealed partial class Win32GameWindow
{
    private unsafe void RegisterWindowClass()
    {
        var wc = new WNDCLASSEXW
        {
            Size = (uint)(nint.Size == 8 ? 80 : 48),
            Style = Win32Const.CsOwnDc,
            WndProc = (nint)(delegate* unmanaged<nint, uint, nuint, nint, nint>)&WndProc,
            Instance = _instance,
            Cursor = LoadCursor(CursorShape.Arrow),
        };
        fixed (char* name = _className)
        {
            wc.ClassName = (nint)name;
            if (User32.RegisterClassExW(ref wc) == 0)
            {
                throw Win32Errors.Fail("RegisterClassExW");
            }
        }

        _classRegistered = true;
    }

    [UnmanagedCallersOnly]
    private static unsafe nint WndProc(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        if (msg == Win32Const.WmNcCreate)
        {
            // CREATESTRUCT.lpCreateParams is the first field; it holds our GCHandle.
            nint createParams = *(nint*)lParam;
            User32.SetWindowLongPtrW(hwnd, Win32Const.GwlpUserData, createParams);
            return User32.DefWindowProcW(hwnd, msg, wParam, lParam);
        }

        nint data = User32.GetWindowLongPtrW(hwnd, Win32Const.GwlpUserData);
        if (data != 0 && GCHandle.FromIntPtr(data).Target is Win32GameWindow window
            && window.HandleMessage(msg, wParam, lParam, out nint result))
        {
            return result;
        }

        return User32.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    /// <summary>Handles a window message. Returns true when the message is fully handled with <paramref name="result"/>.</summary>
    private bool HandleMessage(uint msg, nuint wParam, nint lParam, out nint result)
    {
        result = 0;
        switch (msg)
        {
            case Win32Const.WmClose:
                _closeRequested = true;
                return true;
            case Win32Const.WmEndSession:
                OnEndSession(wParam != 0);
                return true;
            case Win32Const.WmDisplayChange:
                OnDisplayChange();
                return false;
            case Win32Const.WmPowerBroadcast:
                OnPower(wParam);
                result = 1;
                return true;
            case Win32Const.WmSize:
                _width = unchecked((int)(lParam & 0xFFFF));
                _height = unchecked((int)((lParam >> 16) & 0xFFFF));
                if (wParam == Win32Const.SizeMinimized)
                {
                    _width = 0;
                    _height = 0;
                }

                if (_captured && _focused)
                {
                    ApplyCapture();
                }

                RaiseRedraw();
                return false;
            case Win32Const.WmSetFocus:
                _focused = true;
                if (_captured)
                {
                    ApplyCapture();
                }

                return false;
            case Win32Const.WmKillFocus:
                _focused = false;
                _focusLostPending = true;
                ClearHeldInput();
                UpdateButtonCapture();
                QueueEvent(msg, wParam, lParam);
                if (_captured)
                {
                    ReleaseCursorClip();
                }

                return false;
            case Win32Const.WmSetCursor:
                if (_captured && _focused)
                {
                    User32.SetCursor(0);
                    result = 1;
                    return true;
                }

                if (unchecked((short)lParam) == Win32Const.HtClient)
                {
                    User32.SetCursor(_cursor);
                    result = 1;
                    return true;
                }

                return false;
            case Win32Const.WmKeyDown:
            case Win32Const.WmSysKeyDown:
                SetKeyFromMessage((uint)wParam, lParam, true);
                QueueEvent(msg, wParam, lParam);
                return false;
            case Win32Const.WmKeyUp:
            case Win32Const.WmSysKeyUp:
                SetKeyFromMessage((uint)wParam, lParam, false);
                QueueEvent(msg, wParam, lParam);
                if (wParam == Win32Const.VkShift)
                {
                    ReleaseLostShift();
                }

                return false;
            case Win32Const.WmLButtonDown:
            case Win32Const.WmLButtonUp:
                OnButton(0, msg == Win32Const.WmLButtonDown, msg, wParam, lParam);
                return false;
            case Win32Const.WmRButtonDown:
            case Win32Const.WmRButtonUp:
                OnButton(1, msg == Win32Const.WmRButtonDown, msg, wParam, lParam);
                return false;
            case Win32Const.WmMButtonDown:
            case Win32Const.WmMButtonUp:
                OnButton(2, msg == Win32Const.WmMButtonDown, msg, wParam, lParam);
                return false;
            case Win32Const.WmCaptureChanged:
                OnCaptureChanged(lParam);
                return false;
            case Win32Const.WmMouseWheel:
                _wheelPending += unchecked((short)(wParam >> 16)) / 120.0;
                QueueEvent(msg, wParam, lParam);
                return false;
            case Win32Const.WmChar:
                QueueTypedChar((uint)wParam);
                QueueEvent(msg, wParam, lParam);
                return false;
            case Win32Const.WmMouseMove:
                _posX = unchecked((short)lParam);
                _posY = unchecked((short)(lParam >> 16));
                if (!_captured)
                {
                    OnMouseMove(lParam);
                    TrackMouseLeave();
                    QueueEvent(msg, wParam, lParam);
                }

                return false;
            case Win32Const.WmMouseLeave:
                _trackingLeave = false;
                if (!_captured && !_buttonCapture)
                {
                    _posX = _posY = -1;
                    QueueEvent(msg, wParam, lParam);
                }

                return false;
            case Win32Const.WmInput:
                if (_captured)
                {
                    ReadRawMouse(lParam);
                }

                return false;
            case Win32Const.WmGetMinMaxInfo:
                ApplyMinimumSize(lParam);
                return true;
            case Win32Const.WmDpiChanged:
                OnDpiChanged(wParam, lParam);
                return true;
            case Win32Const.WmEnterSizeMove:
            case Win32Const.WmExitSizeMove:
                OnSizeMove(msg == Win32Const.WmEnterSizeMove);
                return false;
            case Win32Const.WmTimer:
                if (wParam != RedrawTimerId)
                {
                    return false;
                }

                RaiseRedraw();
                return true;
            case Win32Const.WmSysCommand:
                // Alt, F10 and Alt+letter would open the (absent) menu, which stops the pump or beeps. Alt+Space still opens the system menu.
                return (wParam & 0xFFF0) == Win32Const.ScKeyMenu && lParam != ' ';
            case Win32Const.WmWake:
                Volatile.Write(ref _wakePosted, 0);
                return true;
            default:
                return false;
        }
    }

    private void OnButton(int button, bool down, uint msg, nuint wParam, nint lParam)
    {
        SetButtonState(button, down);
        QueueEvent(msg, wParam, lParam);
        UpdateButtonCapture();
    }

    /// <summary>Hides the cursor and confines it to the client area; takes effect only while focused.</summary>
    private void ApplyCapture()
    {
        if (!_hidden)
        {
            ClipCursorToClient();
        }

        SetRawMouse(true);
        User32.SetCursor(0);
        _hasMousePos = false;
        _hasRawAbsolute = false;
        Recentre();
    }

    private void ClipCursorToClient()
    {
        var client = default(RECT);
        User32.GetClientRect(_hwnd, ref client);
        var topLeft = new POINT { X = 0, Y = 0 };
        var bottomRight = new POINT { X = client.Right, Y = client.Bottom };
        User32.ClientToScreen(_hwnd, ref topLeft);
        User32.ClientToScreen(_hwnd, ref bottomRight);
        var clip = new RECT { Left = topLeft.X, Top = topLeft.Y, Right = bottomRight.X, Bottom = bottomRight.Y };
        User32.ClipCursor(ref clip);
    }

    private void ReleaseCursorClip()
    {
        if (!_hidden)
        {
            User32.ClipCursorRelease(0); // Would also end the clip of another program.
        }

        SetRawMouse(false);
        User32.SetCursor(_cursor);
        _hasMousePos = false;
        _hasRawAbsolute = false;
    }

    private void Recentre()
    {
        if (_hidden)
        {
            return;
        }

        var client = default(RECT);
        User32.GetClientRect(_hwnd, ref client);
        var centre = new POINT { X = client.Right / 2, Y = client.Bottom / 2 };
        User32.ClientToScreen(_hwnd, ref centre);
        User32.SetCursorPos(centre.X, centre.Y);
    }
}
