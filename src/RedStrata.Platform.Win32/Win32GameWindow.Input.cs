using System;
using System.Buffers.Binary;
using RedStrata.Platform;
using RedStrata.Platform.Win32.Native;

namespace RedStrata.Platform.Win32;

/// <summary>Keyboard, mouse and raw input state.</summary>
public sealed partial class Win32GameWindow
{
    private const int ButtonCount = 3;
    private const int RawBufferBytes = 64;
    internal const int TypedCharsMax = 32;

    private readonly bool[] _keysDown = new bool[(int)Key.Count];
    private readonly bool[] _keysPressedPending = new bool[(int)Key.Count];
    private readonly bool[] _keysPressed = new bool[(int)Key.Count];
    private readonly bool[] _buttonsDown = new bool[ButtonCount];
    private readonly bool[] _buttonsPending = new bool[ButtonCount];
    private readonly bool[] _buttonsPressed = new bool[ButtonCount];
    private readonly byte[] _rawBuffer = new byte[RawBufferBytes];

    private readonly char[] _charsPending = new char[TypedCharsMax];
    private readonly char[] _chars = new char[TypedCharsMax];
    private int _charsPendingCount;
    private int _charsCount;
    private int _posX = -1;
    private int _posY = -1;

    private double _dxPending;
    private double _dyPending;
    private double _wheelPending;
    private double _dx;
    private double _dy;
    private double _wheel;
    private int _mouseX;
    private int _mouseY;
    private bool _hasMousePos;
    private int _rawAbsX;
    private int _rawAbsY;
    private bool _hasRawAbsolute;
    private bool _rawMouse;

    /// <inheritdoc/>
    public bool IsKeyDown(Key key) => InRange((int)key, _keysDown.Length) && _keysDown[(int)key];

    /// <inheritdoc/>
    public bool WasKeyPressed(Key key) => !_redrawing && InRange((int)key, _keysPressed.Length) && _keysPressed[(int)key];

    /// <inheritdoc/>
    public bool IsMouseDown(MouseButton button) => InRange((int)button, ButtonCount) && _buttonsDown[(int)button];

    /// <inheritdoc/>
    public bool WasMousePressed(MouseButton button) => !_redrawing && InRange((int)button, ButtonCount) && _buttonsPressed[(int)button];

    /// <inheritdoc/>
    public (double X, double Y) MouseDelta => _redrawing ? (0, 0) : (_dx, _dy);

    /// <inheritdoc/>
    public (double X, double Y) MousePosition => (_posX, _posY);

    /// <inheritdoc/>
    public int ReadTypedChars(Span<char> output)
    {
        int n = _redrawing ? 0 : Math.Min(_charsCount, output.Length);
        _chars.AsSpan(0, n).CopyTo(output);
        return n;
    }

    /// <summary>Appends a WM_CHAR code unit to a pending buffer if it passes the filter and there is room.</summary>
    internal static bool TryAppendTypedChar(char[] buffer, ref int count, uint code)
    {
        if (code > 0xFFFF || count >= buffer.Length || (code < 0x20 && code != '\b' && code != '\r') || code == 0x7F)
        {
            return false;
        }

        buffer[count++] = (char)code;
        return true;
    }

    /// <summary>Moves the pending typed characters into the readable buffer and clears the pending one.</summary>
    internal static void RollTypedChars(char[] pending, ref int pendingCount, char[] readable, out int readableCount)
    {
        Array.Copy(pending, readable, pendingCount);
        readableCount = pendingCount;
        pendingCount = 0;
    }

    private void QueueTypedChar(uint code) => TryAppendTypedChar(_charsPending, ref _charsPendingCount, code);

    /// <inheritdoc/>
    public double WheelDelta => _redrawing ? 0 : _wheel;

    /// <summary>Moves this pump's accumulated edges and deltas into the readable "last pump" state.</summary>
    private void RollInputEdges()
    {
        RollTypedChars(_charsPending, ref _charsPendingCount, _chars, out _charsCount);
        Array.Copy(_keysPressedPending, _keysPressed, _keysPressed.Length);
        Array.Clear(_keysPressedPending);
        Array.Copy(_buttonsPending, _buttonsPressed, ButtonCount);
        Array.Clear(_buttonsPending);
        _dx = _dxPending;
        _dy = _dyPending;
        _wheel = _wheelPending;
        _dxPending = 0;
        _dyPending = 0;
        _wheelPending = 0;
    }

    private void ClearHeldInput()
    {
        Array.Clear(_keysDown);
        Array.Clear(_buttonsDown);
        _hasMousePos = false;
        _hasRawAbsolute = false;
    }

    /// <summary>
    /// The repeats of a key that was already held when the focus came back make it held, but not pressed. Left and right modifier keys share
    /// a virtual key, so for them "was down" can mean the other one.
    /// </summary>
    private void SetKeyFromMessage(uint vk, nint lParam, bool down)
    {
        const uint vkShift = 0x10, vkAlt = 0x12;
        bool repeat = ((lParam >> 30) & 1) != 0 && vk is < vkShift or > vkAlt;
        SetKey(MapKey(vk, lParam), down, repeat);
    }

    /// <summary>
    /// Windows sends no key-up for the Shift key released first while the other one is held, so the last key-up ends both.
    /// </summary>
    private void ReleaseLostShift()
    {
        ReleaseIfUp(Key.LeftShift, Win32Const.VkLShift);
        ReleaseIfUp(Key.RightShift, (int)Win32Const.VkRShift);

        void ReleaseIfUp(Key key, int virtualKey)
        {
            if (_keysDown[(int)key] && User32.GetKeyState(virtualKey) >= 0)
            {
                SetKey(key, false);
                _events.ReleaseKey(key, CurrentModifiers());
            }
        }
    }

    private void SetKey(Key key, bool down, bool repeat = false)
    {
        int i = (int)key;
        if (key == Key.None || !InRange(i, _keysDown.Length))
        {
            return;
        }

        if (down)
        {
            if (!_keysDown[i] && !repeat)
            {
                _keysPressedPending[i] = true;
            }

            _keysDown[i] = true;
        }
        else
        {
            _keysDown[i] = false;
        }
    }

    private void SetButtonState(int button, bool down)
    {
        if (!InRange(button, ButtonCount))
        {
            return;
        }

        if (down)
        {
            if (!_buttonsDown[button])
            {
                _buttonsPending[button] = true;
            }

            _buttonsDown[button] = true;
        }
        else
        {
            _buttonsDown[button] = false;
        }
    }

    private void OnMouseMove(nint lParam)
    {
        int x = unchecked((short)lParam);
        int y = unchecked((short)(lParam >> 16));
        if (_hasMousePos)
        {
            _dxPending += x - _mouseX;
            _dyPending += y - _mouseY;
        }

        _mouseX = x;
        _mouseY = y;
        _hasMousePos = true;
    }

    /// <summary>
    /// Turns raw mouse messages on or off. They are needed only in relative mode, and each one would end <see cref="WaitEvents"/>.
    /// Runs inside the window procedure, so a failure does not throw; the next capture or focus change tries again.
    /// </summary>
    private unsafe void SetRawMouse(bool enabled)
    {
        if (enabled == _rawMouse)
        {
            return;
        }

        var device = new RAWINPUTDEVICE
        {
            UsagePage = 1,
            Usage = 2,
            Flags = enabled ? 0 : Win32Const.RidevRemove,
            Target = enabled ? _hwnd : 0,
        };
        if (User32.RegisterRawInputDevices(ref device, 1, (uint)sizeof(RAWINPUTDEVICE)) != 0)
        {
            _rawMouse = enabled;
        }
    }

    /// <summary>Accumulates mouse motion from a WM_INPUT message (relative, or absolute as sent by remote desktop and VMs).</summary>
    private unsafe void ReadRawMouse(nint rawHandle)
    {
        uint size = RawBufferBytes;
        uint headerSize = (uint)(nint.Size == 8 ? 24 : 16);
        uint got;
        fixed (byte* buffer = _rawBuffer)
        {
            got = User32.GetRawInputData(rawHandle, Win32Const.RidInput, (nint)buffer, ref size, headerSize);
        }

        if (got == uint.MaxValue || got > RawBufferBytes
            || !TryParseRawMouse(_rawBuffer.AsSpan(0, (int)got), (int)headerSize, out ushort flags, out int x, out int y))
        {
            return;
        }

        if ((flags & Win32Const.MouseMoveAbsolute) == 0)
        {
            _dxPending += x;
            _dyPending += y;
            return;
        }

        // Absolute coordinates are normalised to 0..65535 over the (virtual) screen; convert the change to pixels.
        bool virtualDesk = (flags & Win32Const.MouseVirtualDesktop) != 0;
        int width = User32.GetSystemMetrics(virtualDesk ? Win32Const.SmCxVirtualScreen : Win32Const.SmCxScreen);
        int height = User32.GetSystemMetrics(virtualDesk ? Win32Const.SmCyVirtualScreen : Win32Const.SmCyScreen);
        if (_hasRawAbsolute)
        {
            _dxPending += (x - _rawAbsX) * (double)width / 65535.0;
            _dyPending += (y - _rawAbsY) * (double)height / 65535.0;
        }

        _rawAbsX = x;
        _rawAbsY = y;
        _hasRawAbsolute = true;
    }

    /// <summary>
    /// Reads a RAWINPUT mouse record. RAWMOUSE layout after the header: usFlags u16 @0, button union u32 @4,
    /// ulRawButtons u32 @8, lLastX i32 @12, lLastY i32 @16, ulExtraInformation u32 @20.
    /// </summary>
    internal static bool TryParseRawMouse(ReadOnlySpan<byte> raw, int headerSize, out ushort flags, out int x, out int y)
    {
        flags = 0;
        x = 0;
        y = 0;
        if (headerSize < 16 || raw.Length < headerSize + 24
            || BinaryPrimitives.ReadUInt32LittleEndian(raw) != Win32Const.RimTypeMouse)
        {
            return false;
        }

        var mouse = raw.Slice(headerSize);
        flags = BinaryPrimitives.ReadUInt16LittleEndian(mouse);
        x = BinaryPrimitives.ReadInt32LittleEndian(mouse.Slice(12));
        y = BinaryPrimitives.ReadInt32LittleEndian(mouse.Slice(16));
        return true;
    }

    private static bool InRange(int index, int length) => (uint)index < (uint)length;

    /// <summary>Maps a virtual key (and the message's lParam for left/right disambiguation) to an engine key.</summary>
    internal static Key MapKey(uint vk, nint lParam)
    {
        if (vk >= 0x41 && vk <= 0x5A)
        {
            return Key.A + (int)(vk - 0x41);
        }

        if (vk >= 0x30 && vk <= 0x39)
        {
            return Key.D0 + (int)(vk - 0x30);
        }

        if (vk >= 0x70 && vk <= 0x74)
        {
            return Key.F1 + (int)(vk - 0x70);
        }

        if (vk >= 0x75 && vk <= 0x79)
        {
            return Key.F6 + (int)(vk - 0x75);
        }

        uint scan = unchecked((uint)((lParam >> 16) & 0xFF));
        bool extended = ((lParam >> 24) & 1) != 0;
        return vk switch
        {
            0x20 => Key.Space,
            0x1B => Key.Escape,
            0x0D => Key.Enter,
            0x09 => Key.Tab,
            0x08 => Key.Backspace,
            0x10 => User32.MapVirtualKeyW(scan, Win32Const.MapVkVscToVkEx) == Win32Const.VkRShift ? Key.RightShift : Key.LeftShift,
            0x11 => extended ? Key.RightControl : Key.LeftControl,
            0x12 => extended ? Key.RightAlt : Key.LeftAlt,
            0xA0 => Key.LeftShift,
            0xA1 => Key.RightShift,
            0xA2 => Key.LeftControl,
            0xA3 => Key.RightControl,
            0xA4 => Key.LeftAlt,
            0xA5 => Key.RightAlt,
            0x26 => Key.Up,
            0x28 => Key.Down,
            0x25 => Key.Left,
            0x27 => Key.Right,
            0x7A => Key.F11,
            0x7B => Key.F12,
            0x2E => Key.Delete,
            0xBD => Key.Minus,
            0xBB => Key.Equals,
            0x24 => Key.Home,
            0x23 => Key.End,
            0x21 => Key.PageUp,
            0x22 => Key.PageDown,
            0x2D => Key.Insert,
            0xBC => Key.Comma,
            0xBE => Key.Period,
            0xBF => Key.Slash,
            0xBA => Key.Semicolon,
            0xDE => Key.Quote,
            0xDB => Key.LeftBracket,
            0xDD => Key.RightBracket,
            0xDC => Key.Backslash,
            0xC0 => Key.Backtick,
            _ => Key.None,
        };
    }
}
