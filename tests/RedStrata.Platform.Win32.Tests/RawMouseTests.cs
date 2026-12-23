using System;
using System.Buffers.Binary;
using RedStrata.Platform.Win32;
using RedStrata.Testing;

namespace RedStrata.Platform.Win32.Tests;

public sealed class RawMouseTests
{
    // 64-bit RAWINPUTHEADER: dwType u32, dwSize u32, hDevice ptr, wParam ptr = 24 bytes.
    private const int Header64 = 24;

    private static byte[] Record(int headerSize, uint type, ushort flags, int lastX, int lastY, uint rawButtons = 0xDEADBEEF)
    {
        var b = new byte[headerSize + 24];
        BinaryPrimitives.WriteUInt32LittleEndian(b, type);
        var m = b.AsSpan(headerSize);
        BinaryPrimitives.WriteUInt16LittleEndian(m, flags);
        BinaryPrimitives.WriteUInt32LittleEndian(m.Slice(4), 0x00010001); // button flags/data
        BinaryPrimitives.WriteUInt32LittleEndian(m.Slice(8), rawButtons);
        BinaryPrimitives.WriteInt32LittleEndian(m.Slice(12), lastX);
        BinaryPrimitives.WriteInt32LittleEndian(m.Slice(16), lastY);
        return b;
    }

    [Test]
    public void ReadsLastXAndLastYFromTheirRawMouseOffsets()
    {
        var b = Record(Header64, 0, 0, lastX: 7, lastY: -3);
        Assert.True(Win32GameWindow.TryParseRawMouse(b, Header64, out ushort flags, out int x, out int y));
        Assert.Equal(0, (int)flags);
        Assert.Equal(7, x);
        Assert.Equal(-3, y);
    }

    [Test]
    public void ParsesThe32BitHeaderLayout()
    {
        var b = Record(16, 0, 1, lastX: 30000, lastY: 1200);
        Assert.True(Win32GameWindow.TryParseRawMouse(b, 16, out ushort flags, out int x, out int y));
        Assert.Equal(1, (int)flags);
        Assert.Equal(30000, x);
        Assert.Equal(1200, y);
    }

    [Test]
    public void RejectsNonMouseAndShortRecords()
    {
        Assert.False(Win32GameWindow.TryParseRawMouse(Record(Header64, 1, 0, 5, 5), Header64, out _, out _, out _));
        var shortRecord = Record(Header64, 0, 0, 5, 5).AsSpan(0, Header64 + 20).ToArray();
        Assert.False(Win32GameWindow.TryParseRawMouse(shortRecord, Header64, out _, out _, out _));
    }
}
