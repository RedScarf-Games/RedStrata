using System;

namespace RedStrata.Platform.Win32.Audio;

/// <summary>
/// The system's default sound device with a ring of buffers. Used by one thread at a time; only <see cref="Wake"/> is for others.
/// </summary>
internal interface IWaveDevice : IDisposable
{
    int BufferCount { get; }

    bool IsOpen { get; }

    /// <summary>Returns 0, or an error code of the system.</summary>
    uint Open();

    /// <summary>Drops what still plays. Does nothing if it is not open.</summary>
    void Close();

    /// <summary>The samples of a buffer. Also usable while the device is closed.</summary>
    Span<short> Buffer(int index);

    /// <summary>The device has played the buffer since the last <see cref="Write"/>.</summary>
    bool IsDone(int index);

    /// <summary>Queues a buffer. Returns 0, or an error code of the system.</summary>
    uint Write(int index);

    /// <summary>Waits until a buffer is done, <see cref="Wake"/> is called or the time is over. May return early.</summary>
    void Wait(int milliseconds);

    void Wake();
}
