using System;
using System.Buffers.Binary;
using System.Text;

namespace RedStrata.Core.Serialization;

/// <summary>
/// Bounds-checked little-endian reader over a span. Every read validates the remaining length and throws
/// <see cref="WireFormatException"/> instead of reading past the end; counts and lengths are validated against
/// caller-supplied maxima before anything is allocated.
/// </summary>
public ref struct ByteReader
{
    private readonly ReadOnlySpan<byte> _data;
    private int _position;

    public ByteReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _position = 0;
    }

    public readonly int Position => _position;
    public readonly int Remaining => _data.Length - _position;
    public readonly bool End => _position >= _data.Length;
    public readonly ReadOnlySpan<byte> RemainingSpan => _data[_position..];

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || count > _data.Length - _position)
            throw new WireFormatException($"Truncated data: need {count} bytes at {_position}, have {_data.Length - _position}.");
        ReadOnlySpan<byte> span = _data.Slice(_position, count);
        _position += count;
        return span;
    }

    public void Skip(int count) => Take(count);

    public byte ReadU8() => Take(1)[0];

    public bool ReadBool()
    {
        byte b = ReadU8();
        if (b > 1) throw new WireFormatException($"Invalid bool value {b}.");
        return b == 1;
    }

    public ushort ReadU16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    public short ReadI16() => BinaryPrimitives.ReadInt16LittleEndian(Take(2));
    public uint ReadU32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public int ReadI32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
    public ulong ReadU64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
    public long ReadI64() => BinaryPrimitives.ReadInt64LittleEndian(Take(8));
    public float ReadF32() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));
    public double ReadF64() => BinaryPrimitives.ReadDoubleLittleEndian(Take(8));

    public float ReadFiniteF32()
    {
        float v = ReadF32();
        if (!float.IsFinite(v)) throw new WireFormatException("Non-finite float.");
        return v;
    }

    public double ReadFiniteF64()
    {
        double v = ReadF64();
        if (!double.IsFinite(v)) throw new WireFormatException("Non-finite double.");
        return v;
    }

    public ulong ReadVarU64()
    {
        ulong result = 0;
        for (int shift = 0; shift < 70; shift += 7)
        {
            byte b = ReadU8();
            if (shift == 63 && b > 1) throw new WireFormatException("Varint overflow.");
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
        }
        throw new WireFormatException("Varint too long.");
    }

    public uint ReadVarU32()
    {
        ulong v = ReadVarU64();
        if (v > uint.MaxValue) throw new WireFormatException("Varint exceeds 32 bits.");
        return (uint)v;
    }

    public long ReadVarI64()
    {
        ulong v = ReadVarU64();
        return (long)(v >> 1) ^ -(long)(v & 1);
    }

    public int ReadVarI32()
    {
        long v = ReadVarI64();
        if (v < int.MinValue || v > int.MaxValue) throw new WireFormatException("Varint exceeds 32 bits.");
        return (int)v;
    }

    /// <summary>Reads a varint count and checks it against <paramref name="max"/> before the caller allocates.</summary>
    public int ReadCount(int max)
    {
        uint n = ReadVarU32();
        if (n > (uint)max) throw new WireFormatException($"Count {n} exceeds limit {max}.");
        return (int)n;
    }

    public ReadOnlySpan<byte> ReadBytes(int count) => Take(count);

    public ReadOnlySpan<byte> ReadBlob(int maxBytes) => Take(ReadCount(maxBytes));

    public string ReadString(int maxBytes)
    {
        ReadOnlySpan<byte> bytes = ReadBlob(maxBytes);
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (ArgumentException)
        {
            throw new WireFormatException("Invalid UTF-8 string.");
        }
    }

    public int ReadRange(int min, int max)
    {
        int v = ReadVarI32();
        if (v < min || v > max) throw new WireFormatException($"Value {v} outside [{min}, {max}].");
        return v;
    }

    public void ExpectEnd()
    {
        if (!End) throw new WireFormatException($"{Remaining} unexpected trailing bytes.");
    }
}
