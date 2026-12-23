using System;
using RedStrata.Core.Serialization;
using RedStrata.Testing;

namespace RedStrata.Content.Tests;

/// <summary>Hostile-input tests for id map decoding: every malformed frame must fail with WireFormatException only.</summary>
public sealed class IdMapHostileTests
{
    private static readonly byte[] Magic = { (byte)'R', (byte)'S', (byte)'I', (byte)'M' };

    /// <summary>Wraps a payload in a well-formed frame (valid CRC) so that only the body checks are exercised.</summary>
    private static byte[] Frame(byte[] payload, uint? lengthOverride = null)
    {
        using var w = new ByteWriter(payload.Length + 16);
        w.WriteBytes(Magic);
        w.WriteU16(1);
        w.WriteU32(lengthOverride ?? (uint)payload.Length);
        w.WriteBytes(payload);
        w.WriteU32(Crc32C.Compute(payload));
        return w.ToArray();
    }

    private static byte[] Body(uint next, uint count, params (string Key, uint Id)[] entries)
    {
        using var w = new ByteWriter(64);
        w.WriteVarU32(next);
        w.WriteVarU32(count);
        foreach ((string key, uint id) in entries)
        {
            w.WriteString(key);
            w.WriteVarU32(id);
        }
        return w.ToArray();
    }

    [Test]
    public void RejectsPayloadLengthNearUintMax()
    {
        byte[] data = Frame(new byte[8], uint.MaxValue - 15);
        Assert.Throws<WireFormatException>(() => { IdMap.Deserialize(data); });
    }

    [Test]
    public void RejectsPayloadLengthAboveLimitWithTrailingBytes()
    {
        byte[] data = Frame(new byte[8], (64u << 20) + 1);
        Assert.Throws<WireFormatException>(() => { IdMap.Deserialize(data); });
    }

    [Test]
    public void RejectsHighWaterMarkNearUintMax()
    {
        byte[] data = Frame(Body(uint.MaxValue, 0));
        Assert.Throws<WireFormatException>(() => { IdMap.Deserialize(data); });
    }

    [Test]
    public void RejectsHighWaterMarkAboveEntryLimit()
    {
        byte[] data = Frame(Body((1u << 20) + 1, 0));
        Assert.Throws<WireFormatException>(() => { IdMap.Deserialize(data); });
    }

    [Test]
    public void RejectsCountNearUintMax()
    {
        byte[] data = Frame(Body(0, uint.MaxValue - 1));
        Assert.Throws<WireFormatException>(() => { IdMap.Deserialize(data); });
    }

    [Test]
    public void RejectsIdAboveIntMax()
    {
        byte[] data = Frame(Body(5, 1, ("a:x", 0x80000000u)));
        Assert.Throws<WireFormatException>(() => { IdMap.Deserialize(data); });
    }

    [Test]
    public void RejectsIdAtOrAboveHighWaterMark()
    {
        byte[] data = Frame(Body(2, 1, ("a:x", 2)));
        Assert.Throws<WireFormatException>(() => { IdMap.Deserialize(data); });
    }

    [Test]
    public void RejectsDuplicateIds()
    {
        byte[] data = Frame(Body(2, 2, ("a:x", 0), ("a:y", 0)));
        Assert.Throws<WireFormatException>(() => { IdMap.Deserialize(data); });
    }

    [Test]
    public void RejectsDuplicateKeys()
    {
        byte[] data = Frame(Body(2, 2, ("a:x", 0), ("a:x", 1)));
        Assert.Throws<WireFormatException>(() => { IdMap.Deserialize(data); });
    }

    [Test]
    public void RejectsStringLengthOverflow()
    {
        using var w = new ByteWriter(16);
        w.WriteVarU32(0);
        w.WriteVarU32(1);
        w.WriteVarU32(uint.MaxValue);
        byte[] data = Frame(w.ToArray());
        Assert.Throws<WireFormatException>(() => { IdMap.Deserialize(data); });
    }

    [Test]
    public void RejectsVarintExceedingUint()
    {
        byte[] data = Frame(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0x7F, 0, 0 });
        Assert.Throws<WireFormatException>(() => { IdMap.Deserialize(data); });
    }

    [Test]
    public void AcceptsWellFormedFrameBuiltByHelper()
    {
        IdMap map = IdMap.Deserialize(Frame(Body(2, 2, ("a:x", 0), ("a:y", 1))));
        Assert.Equal(2, map.Count);
        Assert.True(map.TryGetId(ResourceKey.Parse("a:y"), out int id));
        Assert.Equal(1, id);
    }
}
