using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;

namespace RedStrata.Core.Serialization;

/// <summary>
/// Growable little-endian binary writer with varint support, backed by pooled arrays.
/// Dispose returns the buffer to the pool. Reuse one instance per thread with <see cref="Reset"/>.
/// </summary>
public sealed class ByteWriter : IDisposable
{
    private byte[] _buffer;
    private int _position;

    public ByteWriter(int initialCapacity = 256) => _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(16, initialCapacity));

    public int Length => _position;
    public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _position);
    public ReadOnlyMemory<byte> WrittenMemory => _buffer.AsMemory(0, _position);

    public void Reset() => _position = 0;

    public byte[] ToArray() => WrittenSpan.ToArray();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Span<byte> Take(int count)
    {
        if (_position + count > _buffer.Length) Grow(_position + count);
        Span<byte> span = _buffer.AsSpan(_position, count);
        _position += count;
        return span;
    }

    /// <summary>Reserves <paramref name="count"/> bytes and returns their offset for a later <see cref="PatchU16"/>/<see cref="PatchU32"/>.</summary>
    public int Reserve(int count)
    {
        int offset = _position;
        Take(count).Clear();
        return offset;
    }

    public void PatchU16(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(_buffer.AsSpan(offset, 2), value);
    public void PatchU32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(_buffer.AsSpan(offset, 4), value);

    public void WriteU8(byte value) => Take(1)[0] = value;
    public void WriteBool(bool value) => Take(1)[0] = value ? (byte)1 : (byte)0;
    public void WriteU16(ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(Take(2), value);
    public void WriteI16(short value) => BinaryPrimitives.WriteInt16LittleEndian(Take(2), value);
    public void WriteU32(uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Take(4), value);
    public void WriteI32(int value) => BinaryPrimitives.WriteInt32LittleEndian(Take(4), value);
    public void WriteU64(ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(Take(8), value);
    public void WriteI64(long value) => BinaryPrimitives.WriteInt64LittleEndian(Take(8), value);
    public void WriteF32(float value) => BinaryPrimitives.WriteSingleLittleEndian(Take(4), value);
    public void WriteF64(double value) => BinaryPrimitives.WriteDoubleLittleEndian(Take(8), value);

    /// <summary>Unsigned LEB128 varint (1–10 bytes).</summary>
    public void WriteVarU64(ulong value)
    {
        while (value >= 0x80)
        {
            WriteU8((byte)(value | 0x80));
            value >>= 7;
        }
        WriteU8((byte)value);
    }

    public void WriteVarU32(uint value) => WriteVarU64(value);

    /// <summary>Zigzag-encoded signed varint.</summary>
    public void WriteVarI64(long value) => WriteVarU64((ulong)((value << 1) ^ (value >> 63)));

    public void WriteVarI32(int value) => WriteVarU64((uint)((value << 1) ^ (value >> 31)));

    public void WriteBytes(ReadOnlySpan<byte> bytes) => bytes.CopyTo(Take(bytes.Length));

    /// <summary>Varint length followed by raw bytes.</summary>
    public void WriteBlob(ReadOnlySpan<byte> bytes)
    {
        WriteVarU32((uint)bytes.Length);
        WriteBytes(bytes);
    }

    /// <summary>UTF-8 string with a varint byte length.</summary>
    public void WriteString(string value)
    {
        int max = Encoding.UTF8.GetMaxByteCount(value.Length);
        if (max < 128)
        {
            Span<byte> tmp = stackalloc byte[max];
            int n = Encoding.UTF8.GetBytes(value, tmp);
            WriteBlob(tmp[..n]);
            return;
        }
        int count = Encoding.UTF8.GetByteCount(value);
        WriteVarU32((uint)count);
        Encoding.UTF8.GetBytes(value, Take(count));
    }

    /// <summary>Gives direct access to <paramref name="count"/> bytes to fill in place.</summary>
    public Span<byte> GetSpan(int count) => Take(count);

    private void Grow(int needed)
    {
        int size = Math.Max(needed, _buffer.Length * 2);
        byte[] next = ArrayPool<byte>.Shared.Rent(size);
        _buffer.AsSpan(0, _position).CopyTo(next);
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = next;
    }

    public void Dispose()
    {
        if (_buffer.Length == 0) return;
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = [];
        _position = 0;
    }
}
