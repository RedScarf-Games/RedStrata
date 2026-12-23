using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using RedStrata.Assets;
using RedStrata.Core.Serialization;
using RedStrata.Testing;

namespace RedStrata.Assets.Tests;

/// <summary>String table, shader, JSON and raw loader coverage (split from the main loader tests).</summary>
public sealed partial class AssetsRuntimeLoaderTests
{
    // ----- String table (STR ): u32 count, then per entry u32 keyLen, key, u32 valueLen, value.

    private static byte[] StrField(string text)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);
        return Concat(U32((uint)bytes.Length), bytes);
    }

    [Test]
    public void AssetsRuntimeStringTableParsesEntriesWithMultiByteUtf8()
    {
        byte[] data = Concat(U32(2), StrField("greeting"), StrField("caf\u00E9"), StrField("farewell"), StrField("bye"));

        StringTableData table = new StringTableLoader().Parse(data, Info(AssetTypes.StringTable, data));

        Assert.Equal(2, table.Entries.Count);
        Assert.Equal("caf\u00E9", table.Get("greeting", "missing"));
        Assert.Equal("bye", table.Get("farewell", "missing"));
        Assert.Equal("fallback", table.Get("absent", "fallback"));
    }

    [Test]
    public void AssetsRuntimeStringTableRejectsMalformedInput()
    {
        var loader = new StringTableLoader();
        byte[] truncated = U8(1, 0);
        byte[] duplicate = Concat(U32(2), StrField("k"), StrField("a"), StrField("k"), StrField("b"));
        byte[] trailing = Concat(U32(1), StrField("k"), StrField("v"), U8(0));
        byte[] missingValue = Concat(U32(1), StrField("k"));
        byte[] hugeCount = U32((1u << 20) + 1);
        byte[] lengthPastEnd = Concat(U32(1), U32(50), U8(0x61));
        byte[] badUtf8Key = Concat(U32(1), U32(2), U8(0xC3, 0x28), StrField("v"));

        foreach (byte[] bad in new[] { truncated, duplicate, trailing, missingValue, hugeCount, lengthPastEnd, badUtf8Key })
        {
            byte[] captured = bad;
            Assert.Throws<WireFormatException>(() => loader.Parse(captured, Info(AssetTypes.StringTable, captured)));
        }
    }

    // ----- Shader (GLSL): UTF-8 text, at most 16 MiB.

    [Test]
    public void AssetsRuntimeShaderParsesUtf8Source()
    {
        byte[] data = RuntimeTestUtil.Bytes("#version 450\nvoid main() {}\n");
        ShaderSource shader = new ShaderSourceLoader().Parse(data, Info(AssetTypes.Shader, data));
        Assert.Equal("#version 450\nvoid main() {}\n", shader.Text);
    }

    [Test]
    public void AssetsRuntimeShaderRejectsInvalidUtf8AndOversize()
    {
        var loader = new ShaderSourceLoader();
        byte[] invalid = U8(0x76, 0xC3, 0x28);
        byte[] oversized = new byte[(1 << 24) + 1];
        Assert.Throws<WireFormatException>(() => loader.Parse(invalid, Info(AssetTypes.Shader, invalid)));
        Assert.Throws<WireFormatException>(() => loader.Parse(oversized, Info(AssetTypes.Shader, oversized)));
    }

    // ----- JSON (JSON): validated UTF-8, nesting at most 64.

    [Test]
    public void AssetsRuntimeJsonParsesValidDocument()
    {
        byte[] data = RuntimeTestUtil.Bytes("{\"name\":\"stone\",\"hp\":12}");
        JsonBlob blob = new JsonBlobLoader().Parse(data, Info(AssetTypes.Json, data));

        Assert.SequenceEqual(data, blob.Utf8);
        using System.Text.Json.JsonDocument doc = blob.ParseDocument();
        Assert.Equal(12, doc.RootElement.GetProperty("hp").GetInt32());
    }

    [Test]
    public void AssetsRuntimeJsonRejectsMalformedAndDeepInput()
    {
        var loader = new JsonBlobLoader();
        byte[] truncated = RuntimeTestUtil.Bytes("{\"a\":");
        byte[] trailingGarbage = RuntimeTestUtil.Bytes("{} x");
        byte[] tooDeep = RuntimeTestUtil.Bytes(new string('[', 65) + new string(']', 65));

        foreach (byte[] bad in new[] { truncated, trailingGarbage, tooDeep })
        {
            byte[] captured = bad;
            Assert.Throws<WireFormatException>(() => loader.Parse(captured, Info(AssetTypes.Json, captured)));
        }
    }

    // ----- Raw (RAW ): bytes copied verbatim.

    [Test]
    public void AssetsRuntimeRawReturnsIndependentCopy()
    {
        byte[] data = { 1, 2, 3, 4 };
        byte[] result = new RawLoader().Parse(data, Info(AssetTypes.Raw, data));

        Assert.SequenceEqual(data, result);
        data[0] = 99;
        Assert.Equal((byte)1, result[0]);
    }

    [Test]
    public void AssetsRuntimeRawAcceptsEmptyInput()
    {
        byte[] data = Array.Empty<byte>();
        byte[] result = new RawLoader().Parse(data, Info(AssetTypes.Raw, data));
        Assert.Equal(0, result.Length);
    }
}
