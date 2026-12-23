using System.Runtime.InteropServices;

namespace RedStrata.Platform.Win32.Native;

/// <summary>WAVEFORMATEX (packed to 2 bytes as in mmreg.h; 18 bytes).</summary>
[StructLayout(LayoutKind.Sequential, Pack = 2)]
internal struct WAVEFORMATEX
{
    public ushort FormatTag;
    public ushort Channels;
    public uint SamplesPerSec;
    public uint AvgBytesPerSec;
    public ushort BlockAlign;
    public ushort BitsPerSample;
    public ushort ExtraSize;
}

/// <summary>WAVEHDR on x64 (48 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WAVEHDR
{
    public byte* Data;
    public uint BufferLength;
    public uint BytesRecorded;
    public nint User;
    public uint Flags;
    public uint Loops;
    public WAVEHDR* Next;
    public nint Reserved;
}

/// <summary>winmm.dll waveOut imports.</summary>
internal static unsafe partial class WinMm
{
    internal const uint CallbackEvent = 0x00050000;
    internal const uint WaveMapper = 0xFFFFFFFF;
    internal const uint HeaderDone = 0x1;

    [LibraryImport("winmm.dll", EntryPoint = "waveOutOpen")]
    internal static partial uint waveOutOpen(out nint handle, uint deviceId, WAVEFORMATEX* format, nint callback, nint instance, uint flags);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutPrepareHeader")]
    internal static partial uint waveOutPrepareHeader(nint handle, WAVEHDR* header, uint size);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutWrite")]
    internal static partial uint waveOutWrite(nint handle, WAVEHDR* header, uint size);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutUnprepareHeader")]
    internal static partial uint waveOutUnprepareHeader(nint handle, WAVEHDR* header, uint size);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutReset")]
    internal static partial uint waveOutReset(nint handle);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutClose")]
    internal static partial uint waveOutClose(nint handle);
}
