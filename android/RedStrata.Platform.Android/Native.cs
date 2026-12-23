using System.Runtime.InteropServices;

namespace RedStrata.Platform.Android;

/// <summary>Functions of libEGL.so and libandroid.so. Both are part of the system, so no NDK is needed.</summary>
internal static unsafe partial class Native
{
    public const int EglAlphaSize = 0x3021;
    public const int EglBlueSize = 0x3022;
    public const int EglGreenSize = 0x3023;
    public const int EglRedSize = 0x3024;
    public const int EglDepthSize = 0x3025;
    public const int EglNativeVisualId = 0x302E;
    public const int EglSamples = 0x3031;
    public const int EglSurfaceType = 0x3033;
    public const int EglNone = 0x3038;
    public const int EglRenderableType = 0x3040;
    public const int EglHeight = 0x3056;
    public const int EglWidth = 0x3057;
    public const int EglContextClientVersion = 0x3098;
    public const int EglContextLost = 0x300E;
    public const int EglMaxSwapInterval = 0x303C;
    public const int EglPbufferBit = 1;
    public const int EglWindowBit = 4;
    public const int EglOpenGlEs3Bit = 0x40;

    private const string Egl = "libEGL.so";
    private const string Lib = "libandroid.so";

    [LibraryImport(Egl)]
    public static partial nint eglGetDisplay(nint nativeDisplay);

    [LibraryImport(Egl)]
    public static partial uint eglInitialize(nint display, int* major, int* minor);

    [LibraryImport(Egl)]
    public static partial uint eglTerminate(nint display);

    [LibraryImport(Egl)]
    public static partial uint eglChooseConfig(nint display, int* attributes, nint* configs, int size, int* count);

    [LibraryImport(Egl)]
    public static partial uint eglGetConfigAttrib(nint display, nint config, int attribute, int* value);

    [LibraryImport(Egl)]
    public static partial nint eglCreateContext(nint display, nint config, nint share, int* attributes);

    [LibraryImport(Egl)]
    public static partial uint eglDestroyContext(nint display, nint context);

    [LibraryImport(Egl)]
    public static partial nint eglCreateWindowSurface(nint display, nint config, nint window, int* attributes);

    [LibraryImport(Egl)]
    public static partial nint eglCreatePbufferSurface(nint display, nint config, int* attributes);

    [LibraryImport(Egl)]
    public static partial uint eglDestroySurface(nint display, nint surface);

    [LibraryImport(Egl)]
    public static partial uint eglQuerySurface(nint display, nint surface, int attribute, int* value);

    [LibraryImport(Egl)]
    public static partial uint eglMakeCurrent(nint display, nint draw, nint read, nint context);

    [LibraryImport(Egl)]
    public static partial uint eglSwapBuffers(nint display, nint surface);

    [LibraryImport(Egl)]
    public static partial uint eglSwapInterval(nint display, int interval);

    [LibraryImport(Egl)]
    public static partial int eglGetError();

    [LibraryImport(Egl, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint eglGetProcAddress(string name);

    [LibraryImport(Egl)]
    public static partial uint eglReleaseThread();

    [LibraryImport(Lib)]
    public static partial nint ANativeWindow_fromSurface(nint env, nint surface);

    [LibraryImport(Lib)]
    public static partial void ANativeWindow_release(nint window);

    [LibraryImport(Lib)]
    public static partial void ANativeWindow_acquire(nint window);

    [LibraryImport(Lib)]
    public static partial int ANativeWindow_setBuffersGeometry(nint window, int width, int height, int format);

    [LibraryImport(Lib)]
    public static partial nint AAssetManager_fromJava(nint env, nint assetManager);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint AAssetManager_open(nint manager, string path, int mode);

    [LibraryImport(Lib)]
    public static partial long AAsset_getLength64(nint asset);

    [LibraryImport(Lib)]
    public static partial nint AAsset_getBuffer(nint asset);

    [LibraryImport(Lib)]
    public static partial void AAsset_close(nint asset);
}
