using System;
using RedStrata.Platform.Win32.Native;

namespace RedStrata.Platform.Win32;

/// <summary>OpenGL context creation, function loading and loss of the graphics device.</summary>
public sealed partial class Win32GameWindow
{
    /// <summary>wglCreateContextAttribsARB.</summary>
    private nint _createContext;

    /// <summary>glGetGraphicsResetStatus, or 0 when the driver does not report resets.</summary>
    private nint _getResetStatus;

    /// <inheritdoc/>
    public nint GetProcAddress(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_disposed)
        {
            return 0;
        }

        nint proc = OpenGL32.wglGetProcAddress(name);
        if (IsValidProc(proc))
        {
            return proc;
        }

        // GL 1.1 entry points are exported by opengl32.dll itself, not returned by wglGetProcAddress.
        return _glModule == 0 ? 0 : Kernel32.GetProcAddress(_glModule, name);
    }

    /// <summary>
    /// Replaces the OpenGL context by a new one, as after the loss of the graphics device on a phone: all object names of the old one are
    /// gone. Call <c>GlApi.RestoreResources</c> next. For tests of that.
    /// </summary>
    public void RecreateContext()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        OpenGL32.wglMakeCurrent(0, 0);
        OpenGL32.wglDeleteContext(_glContext);
        _glContext = 0;
        UseNewContext();
    }

    private unsafe void CreateGlContext()
    {
        _hdc = User32.GetDC(_hwnd);
        if (_hdc == 0)
        {
            throw Win32Errors.Fail("GetDC");
        }

        var pfd = new PIXELFORMATDESCRIPTOR
        {
            Size = 40,
            Version = 1,
            Flags = Win32Const.PfdDrawToWindow | Win32Const.PfdSupportOpenGl | Win32Const.PfdDoubleBuffer,
            ColorBits = 32,
            DepthBits = 24,
            StencilBits = 8,
        };
        int format = Gdi32.ChoosePixelFormat(_hdc, ref pfd);
        if (format == 0 || Gdi32.SetPixelFormat(_hdc, format, ref pfd) == 0)
        {
            throw Win32Errors.Fail("SetPixelFormat");
        }

        // A legacy context is needed first to reach wglCreateContextAttribsARB.
        nint legacy = OpenGL32.wglCreateContext(_hdc);
        if (legacy == 0)
        {
            throw Win32Errors.Fail("wglCreateContext");
        }

        try
        {
            if (OpenGL32.wglMakeCurrent(_hdc, legacy) == 0)
            {
                throw Win32Errors.Fail("wglMakeCurrent");
            }

            nint createAttribs = OpenGL32.wglGetProcAddress("wglCreateContextAttribsARB");
            if (!IsValidProc(createAttribs))
            {
                throw new PlatformNotSupportedException("OpenGL 3.3 core is unavailable: wglCreateContextAttribsARB is missing.");
            }

            _createContext = createAttribs;
            _drawDc = _hidden ? CreatePixelBuffer() : _hdc;
        }
        finally
        {
            OpenGL32.wglMakeCurrent(0, 0);
            OpenGL32.wglDeleteContext(legacy);
        }

        UseNewContext();
    }

    private unsafe void UseNewContext()
    {
        // Without the option to report a reset the game still runs, so an old driver may refuse it.
        _glContext = CreateContext(reportReset: true);
        if (_glContext == 0)
        {
            _glContext = CreateContext(reportReset: false);
        }

        if (_glContext == 0)
        {
            throw new PlatformNotSupportedException(_profile == GraphicsProfile.Es30
                ? "OpenGL ES 3.0 is unavailable: the graphics driver does not support WGL_EXT_create_context_es2_profile."
                : "OpenGL 3.3 core context creation failed; the GPU driver may not support OpenGL 3.3.");
        }

        if (OpenGL32.wglMakeCurrent(_drawDc, _glContext) == 0)
        {
            throw Win32Errors.Fail("wglMakeCurrent");
        }

        _getResetStatus = 0;
        foreach (string name in (ReadOnlySpan<string>)["glGetGraphicsResetStatus", "glGetGraphicsResetStatusKHR", "glGetGraphicsResetStatusARB"])
        {
            nint proc = OpenGL32.wglGetProcAddress(name);
            if (IsValidProc(proc))
            {
                _getResetStatus = proc;
                break;
            }
        }

        ApplySwapInterval();
    }

    private unsafe nint CreateContext(bool reportReset)
    {
        bool es = _profile == GraphicsProfile.Es30;
        int* attribs = stackalloc int[]
        {
            Win32Const.WglContextMajorVersion, 3,
            Win32Const.WglContextMinorVersion, es ? 0 : 3,
            Win32Const.WglContextProfileMask, es ? Win32Const.WglContextEs2ProfileBit : Win32Const.WglContextCoreProfileBit,
            Win32Const.WglContextFlags, _debug ? Win32Const.WglContextDebugBit : 0,
            reportReset ? Win32Const.WglContextResetNotificationStrategy : 0, Win32Const.WglLoseContextOnReset,
            0,
        };
        return ((delegate* unmanaged<nint, nint, int*, nint>)_createContext)(_drawDc, 0, attribs);
    }

    /// <summary>
    /// After a reset OpenGL accepts every call and draws nothing. A new context would need all resources of the game again, so the window gives
    /// up instead.
    /// </summary>
    private unsafe void CheckGraphics()
    {
        uint status = _getResetStatus == 0 ? 0 : ((delegate* unmanaged<uint>)_getResetStatus)();
        if (status != 0)
        {
            throw new GraphicsLostException($"The graphics device was reset (0x{status:X}).");
        }
    }

    /// <summary>WGL and GetProcAddress return 0, 1, 2, 3 or -1 for failure.</summary>
    private static bool IsValidProc(nint proc) => proc != 0 && proc != 1 && proc != 2 && proc != 3 && proc != -1;
}
