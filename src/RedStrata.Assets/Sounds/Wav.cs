using System;
using System.Buffers.Binary;
using System.IO;
using RedStrata.Core.Serialization;

namespace RedStrata.Assets.Sounds;

/// <summary>Codec of RIFF/WAVE files.</summary>
public static class Wav
{
    internal const int MaxChannels = 8;
    internal const int MinSampleRate = 1000;
    internal const int MaxSampleRate = 384000;
    /// <summary>Largest decoded sample data, in bytes of 16-bit samples.</summary>
    internal const int MaxPcmBytes = (1 << 30) - 12;
    private const int HeaderSize = 44;

    /// <summary>
    /// Decodes PCM 8/16/24-bit or float32 WAV data into 16-bit samples. Throws <see cref="WireFormatException"/> for
    /// damaged or unsupported files.
    /// </summary>
    public static PcmAudioData Decode(ReadOnlySpan<byte> file)
    {
        if (file.Length < 12 || !file[..4].SequenceEqual("RIFF"u8) || !file.Slice(8, 4).SequenceEqual("WAVE"u8))
            throw Fail("not a RIFF/WAVE file");

        int pos = 12;
        bool haveFmt = false;
        int format = 0, channels = 0, bits = 0, blockAlign = 0;
        uint rate = 0;
        int dataStart = -1, dataLen = 0;

        while (file.Length - pos >= 8)
        {
            uint size = U32(file, pos + 4);
            int body = pos + 8;
            if (size > (uint)(file.Length - body))
                throw Fail("chunk exceeds file size");
            int len = (int)size;
            ReadOnlySpan<byte> id = file.Slice(pos, 4);
            if (id.SequenceEqual("fmt "u8))
            {
                if (len < 16) throw Fail("fmt chunk too small");
                format = U16(file, body);
                channels = U16(file, body + 2);
                rate = U32(file, body + 4);
                blockAlign = U16(file, body + 12);
                bits = U16(file, body + 14);
                if (format == 0xFFFE)
                {
                    if (len < 40 || U16(file, body + 16) < 22)
                        throw Fail("malformed WAVE_FORMAT_EXTENSIBLE fmt chunk");
                    format = U16(file, body + 24);
                }
                haveFmt = true;
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (!haveFmt) throw Fail("data chunk before fmt chunk");
                dataStart = body;
                dataLen = len;
                break;
            }

            // Chunks are padded to even sizes; the pad byte of the last one may be missing.
            long next = (long)body + len + (len & 1);
            if (next > file.Length) break;
            pos = (int)next;
        }

        if (!haveFmt) throw Fail("missing fmt chunk");
        if (dataStart < 0) throw Fail("missing data chunk");
        if (format != 1 && format != 3) throw Fail($"unsupported WAV format tag {format}");
        if (channels < 1 || channels > MaxChannels) throw Fail($"channel count {channels} out of range 1..{MaxChannels}");
        if (rate < MinSampleRate || rate > MaxSampleRate) throw Fail($"sample rate {rate} out of range");

        int bytesPerSample;
        if (format == 1 && (bits == 8 || bits == 16 || bits == 24)) bytesPerSample = bits / 8;
        else if (format == 3 && bits == 32) bytesPerSample = 4;
        else throw Fail($"unsupported sample format {format} with {bits} bits");

        if (blockAlign != channels * bytesPerSample) throw Fail("blockAlign does not match channels and sample size");
        if (dataLen % blockAlign != 0) throw Fail("data length is not a whole number of frames");

        int frames = dataLen / blockAlign;
        if ((long)frames * channels * 2 > MaxPcmBytes) throw Fail("audio too large");

        var samples = new short[frames * channels];
        int src = dataStart;
        for (int i = 0; i < samples.Length; i++, src += bytesPerSample)
        {
            samples[i] = format == 3 ? FloatToPcm16(file, src) : IntToPcm16(file, src, bits);
        }
        return new PcmAudioData((int)rate, channels, frames, samples);
    }

    /// <summary>
    /// Writes interleaved 16-bit samples as a canonical WAV file with a 44-byte header. The number of samples must be a
    /// whole number of frames.
    /// </summary>
    public static void Write(Stream output, ReadOnlySpan<short> samples, int channels, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channels, MaxChannels);
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, MinSampleRate);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sampleRate, MaxSampleRate);
        if (samples.Length % channels != 0)
            throw new ArgumentException($"{samples.Length} samples are not whole frames of {channels} channels.", nameof(samples));
        if (samples.Length > MaxPcmBytes / 2)
            throw new ArgumentException("Too many samples for one file.", nameof(samples));

        int dataLen = samples.Length * 2;
        var file = new byte[HeaderSize + dataLen];
        Span<byte> s = file;
        "RIFF"u8.CopyTo(s);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..], 36 + dataLen);
        "WAVEfmt "u8.CopyTo(s[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(s[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(s[22..], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(s[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(s[28..], sampleRate * channels * 2);
        BinaryPrimitives.WriteInt16LittleEndian(s[32..], (short)(channels * 2));
        BinaryPrimitives.WriteInt16LittleEndian(s[34..], 16);
        "data"u8.CopyTo(s[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[40..], dataLen);
        for (int i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(s[(HeaderSize + i * 2)..], samples[i]);
        }
        output.Write(file);
    }

    private static WireFormatException Fail(string message) => new(message);

    private static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);

    private static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

    private static short IntToPcm16(ReadOnlySpan<byte> d, int off, int bits)
    {
        switch (bits)
        {
            case 8:
                return (short)((d[off] - 128) << 8);
            case 16:
                return (short)(d[off] | (d[off + 1] << 8));
            default:
            {
                int v = d[off] | (d[off + 1] << 8) | (d[off + 2] << 16);
                if ((v & 0x800000) != 0) v -= 0x1000000;
                int r = (v + 128) >> 8;
                return (short)Math.Clamp(r, -32768, 32767);
            }
        }
    }

    /// <summary>Decodes an IEEE float32 sample without floating-point types, then quantises to int16.</summary>
    private static short FloatToPcm16(ReadOnlySpan<byte> d, int off)
    {
        uint bits = U32(d, off);
        bool negative = (bits >> 31) != 0;
        int exponent = (int)((bits >> 23) & 0xFF);
        uint mantissa = bits & 0x7FFFFF;
        double value;
        if (exponent == 0xFF)
        {
            if (mantissa != 0) return 0;
            value = 1.0;
        }
        else if (exponent == 0)
        {
            value = Math.ScaleB((double)mantissa, -149);
        }
        else
        {
            value = Math.ScaleB((double)(mantissa + 0x800000u), exponent - 150);
        }
        if (negative) value = -value;
        value = Math.Clamp(value, -1.0, 1.0);
        double scaled = Math.Round(value * 32767.0, MidpointRounding.AwayFromZero);
        return (short)scaled;
    }
}
