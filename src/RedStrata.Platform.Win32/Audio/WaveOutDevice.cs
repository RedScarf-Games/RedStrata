using System;
using System.Runtime.InteropServices;
using RedStrata.Platform;
using RedStrata.Platform.Win32.Native;

namespace RedStrata.Platform.Win32.Audio;

/// <summary>16-bit PCM through the legacy waveOut API. Windows itself moves the sound when the user chooses another default device.</summary>
internal sealed unsafe class WaveOutDevice : IWaveDevice
{
    private readonly AudioFormat _format;
    private readonly int _bufferBytes;
    private readonly nint _event;
    private nint _wave;
    private WAVEHDR* _headers;
    private byte* _data;

    public WaveOutDevice(AudioFormat format, int bufferCount, int framesPerBuffer)
    {
        _format = format;
        BufferCount = bufferCount;
        _bufferBytes = framesPerBuffer * format.Channels * sizeof(short);
        _event = Kernel32.CreateEventW(0, 0, 0, 0);
        if (_event == 0)
        {
            throw Win32Errors.Fail("CreateEventW");
        }

        Allocate();
    }

    public int BufferCount { get; }

    public bool IsOpen => _wave != 0;

    public uint Open()
    {
        var wf = new WAVEFORMATEX
        {
            FormatTag = 1,
            Channels = (ushort)_format.Channels,
            SamplesPerSec = (uint)_format.SampleRate,
            BitsPerSample = 16,
            BlockAlign = (ushort)(_format.Channels * 2),
            AvgBytesPerSec = (uint)(_format.SampleRate * _format.Channels * 2),
            ExtraSize = 0,
        };
        uint error = WinMm.waveOutOpen(out nint wave, WinMm.WaveMapper, &wf, _event, 0, WinMm.CallbackEvent);
        if (error != 0)
        {
            return error;
        }

        _wave = wave;
        for (int i = 0; i < BufferCount; i++)
        {
            error = WinMm.waveOutPrepareHeader(_wave, &_headers[i], (uint)sizeof(WAVEHDR));
            if (error != 0)
            {
                Close();
                return error;
            }
        }

        return 0;
    }

    public void Close()
    {
        if (_wave == 0)
        {
            return;
        }

        bool released = WinMm.waveOutReset(_wave) == 0;
        for (int i = 0; i < BufferCount; i++)
        {
            released &= WinMm.waveOutUnprepareHeader(_wave, &_headers[i], (uint)sizeof(WAVEHDR)) == 0;
        }

        released &= WinMm.waveOutClose(_wave) == 0;
        _wave = 0;
        if (released)
        {
            for (int i = 0; i < BufferCount; i++)
            {
                _headers[i].Flags = 0;
            }
        }
        else
        {
            // The driver may still own the buffers of a device that was unplugged: leak them deliberately.
            Allocate();
        }
    }

    public Span<short> Buffer(int index) => new(_headers[index].Data, _bufferBytes / sizeof(short));

    public bool IsDone(int index) => (_headers[index].Flags & WinMm.HeaderDone) != 0;

    public uint Write(int index) => WinMm.waveOutWrite(_wave, &_headers[index], (uint)sizeof(WAVEHDR));

    public void Wait(int milliseconds) => Kernel32.WaitForSingleObject(_event, (uint)milliseconds);

    public void Wake() => Kernel32.SetEvent(_event);

    public void Dispose()
    {
        if (_headers == null)
        {
            return;
        }

        Close();
        Kernel32.CloseHandle(_event);
        NativeMemory.Free(_headers);
        NativeMemory.Free(_data);
        _headers = null;
        _data = null;
    }

    private void Allocate()
    {
        _headers = (WAVEHDR*)NativeMemory.AllocZeroed((nuint)(BufferCount * sizeof(WAVEHDR)));
        _data = (byte*)NativeMemory.AllocZeroed((nuint)(BufferCount * _bufferBytes));
        for (int i = 0; i < BufferCount; i++)
        {
            _headers[i].Data = _data + (i * _bufferBytes);
            _headers[i].BufferLength = (uint)_bufferBytes;
        }
    }
}
