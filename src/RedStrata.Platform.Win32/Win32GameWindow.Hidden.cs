using System;
using System.Threading;
using RedStrata.Platform.Win32.Native;

namespace RedStrata.Platform.Win32;

/// <summary>
/// Drawing of a window that is never shown. The pixels of such a window are undefined in OpenGL, so the default framebuffer is a WGL pixel
/// buffer of the same size instead. For the renderers nothing changes.
/// </summary>
public sealed unsafe partial class Win32GameWindow
{
    private const double HiddenFrameTime = 1.0 / 60;

    private delegate* unmanaged<nint, int, int, int, int*, nint> _createPbuffer;
    private delegate* unmanaged<nint, nint> _getPbufferDc;
    private delegate* unmanaged<nint, nint, int> _releasePbufferDc;
    private delegate* unmanaged<nint, int> _destroyPbuffer;
    private nint _pixelBuffer;
    private int _pixelFormat;
    private int _bufferWidth;
    private int _bufferHeight;
    private double _nextFrame;

    /// <summary>Creates the first pixel buffer and returns its device context. Needs a current context.</summary>
    private nint CreatePixelBuffer()
    {
        var choose = (delegate* unmanaged<nint, int*, float*, uint, int*, uint*, int>)PbufferProc("wglChoosePixelFormatARB");
        _createPbuffer = (delegate* unmanaged<nint, int, int, int, int*, nint>)PbufferProc("wglCreatePbufferARB");
        _getPbufferDc = (delegate* unmanaged<nint, nint>)PbufferProc("wglGetPbufferDCARB");
        _releasePbufferDc = (delegate* unmanaged<nint, nint, int>)PbufferProc("wglReleasePbufferDCARB");
        _destroyPbuffer = (delegate* unmanaged<nint, int>)PbufferProc("wglDestroyPbufferARB");
        ReadOnlySpan<int> wanted =
        [
            Win32Const.WglDrawToPbuffer, 1,
            Win32Const.WglSupportOpenGl, 1,
            Win32Const.WglDoubleBuffer, 1,
            Win32Const.WglAcceleration, Win32Const.WglFullAcceleration,
            Win32Const.WglPixelType, Win32Const.WglTypeRgba,
            Win32Const.WglColorBits, 24,
            Win32Const.WglAlphaBits, 8,
            Win32Const.WglDepthBits, 24,
            Win32Const.WglStencilBits, 8,
            0,
        ];
        int format = 0;
        uint count = 0;
        fixed (int* p = wanted)
        {
            if (choose(_hdc, p, null, 1, &format, &count) == 0 || count == 0)
            {
                throw new PlatformNotSupportedException("A hidden window is not possible: the graphics driver has no format for pixel buffers.");
            }
        }

        _pixelFormat = format;
        _pixelBuffer = AllocatePixelBuffer(out nint dc);
        return dc;
    }

    /// <summary>Replaces the pixel buffer after a change of the window size. The picture in it is lost.</summary>
    private void FollowWindowSize()
    {
        if (_width <= 0 || _height <= 0 || (_width == _bufferWidth && _height == _bufferHeight))
        {
            return;
        }

        nint buffer = AllocatePixelBuffer(out nint dc);
        if (OpenGL32.wglMakeCurrent(dc, _glContext) == 0)
        {
            Exception error = Win32Errors.Fail("wglMakeCurrent");
            ReleasePixelBuffer(buffer, dc);
            throw error;
        }

        ReleasePixelBuffer(_pixelBuffer, _drawDc);
        _pixelBuffer = buffer;
        _drawDc = dc;
    }

    private nint AllocatePixelBuffer(out nint dc)
    {
        int end = 0;
        nint buffer = _createPbuffer(_hdc, _pixelFormat, _width, _height, &end);
        dc = buffer == 0 ? 0 : _getPbufferDc(buffer);
        if (dc == 0)
        {
            ReleasePixelBuffer(buffer, 0);
            throw new InvalidOperationException($"The graphics driver could not create a pixel buffer of {_width} x {_height}.");
        }

        (_bufferWidth, _bufferHeight) = (_width, _height);
        return buffer;
    }

    private void ReleasePixelBuffer(nint buffer, nint dc)
    {
        if (buffer == 0)
        {
            return;
        }

        if (dc != 0)
        {
            _releasePbufferDc(buffer, dc);
        }

        _destroyPbuffer(buffer);
    }

    /// <summary>
    /// Keeps the frame rate on average: a frame that is late by less than its length is made up for by the next one, after a longer stall one
    /// frame comes without a wait. For a hidden window it stands in for the wait for the display, so that it does not take the whole
    /// graphics card.
    /// </summary>
    private void WaitForNextFrame(double frameTime)
    {
        double now = TimeSeconds, wait = _nextFrame - now;
        _nextFrame = Math.Max(_nextFrame + frameTime, now);
        if (wait > 0)
        {
            Thread.Sleep((int)Math.Ceiling(wait * 1000));
        }
    }

    private static nint PbufferProc(string name)
    {
        nint proc = OpenGL32.wglGetProcAddress(name);
        return IsValidProc(proc) ? proc : throw new PlatformNotSupportedException($"A hidden window is not possible: {name} is missing.");
    }
}
