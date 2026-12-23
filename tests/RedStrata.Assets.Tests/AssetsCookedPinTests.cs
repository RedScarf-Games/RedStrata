using System;
using System.Buffers.Binary;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Core.Jobs;
using RedStrata.Core.Serialization;
using RedStrata.Testing;

namespace RedStrata.Assets.Tests;

/// <summary>Cooked bytes of PNG and WAV sources, pinned to the values produced before the decoders moved to the runtime.</summary>
public sealed class AssetsCookedPinTests
{
    [Test]
    public void CookedPngAndWavBytesAreUnchanged()
    {
        using var tree = new AssetsTestTree();
        var rgba = new byte[5 * 3 * 4];
        for (int i = 0; i < rgba.Length; i++) rgba[i] = (byte)(i * 37 + i / 7);
        byte[] png = AssetsPngTests.EncodePng(5, 3, 6, rgba, new[] { 0, 1, 4 });
        tree.Write("a.png", png);
        tree.Write("b.lin.png", png);
        tree.Write("mono.wav", AssetsTestTree.Wav(9));
        tree.Write("float.wav", FloatStereoWav());

        using var jobs = new JobScheduler(2);
        CookReport report = AssetsTestTree.MakeCooker(null, PlatformProfile.Desktop, jobs).Cook(tree.Root);
        Assert.Equal(0, report.Failed);
        var actual = new System.Text.StringBuilder();
        foreach (CookedAsset asset in report.Assets)
        {
            actual.Append(asset.Path).Append(':').Append(asset.Data.Length).Append(':')
                .Append(XxHash64.Compute(asset.Data).ToString("x16")).Append(';');
        }
        Assert.Equal("a.png:88:0d05af5119fb8615;b.lin.png:88:a3ad656238fd1792;float.wav:32:84c6d8a58bfa7d2b;mono.wav:30:e3a4e30dc1178c95;", actual.ToString());
    }

    private static byte[] FloatStereoWav()
    {
        float[] values = [0f, 1f, -1f, 0.5f, -0.25f, 2f, float.NaN, float.PositiveInfinity, 1e-40f, 0.333f];
        var b = new byte[44 + values.Length * 4];
        "RIFF"u8.CopyTo(b);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4), b.Length - 8);
        "WAVEfmt "u8.CopyTo(b.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(20), 3);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(22), 2);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(24), 44100);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(28), 44100 * 8);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(32), 8);
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(34), 32);
        "data"u8.CopyTo(b.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(40), values.Length * 4);
        for (int i = 0; i < values.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(44 + i * 4), values[i]);
        return b;
    }
}
