using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Core.Jobs;

namespace RedStrata.Assets.Tests;

/// <summary>A throwaway source tree on disk plus helpers shared by the cook and dev tests.</summary>
internal sealed class AssetsTestTree : IDisposable
{
    public AssetsTestTree()
    {
        Root = Path.Combine(Path.GetTempPath(), "rs-assets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string Cache => Path.Combine(Root, ".rscache");

    public void Write(string rel, byte[] data)
    {
        string full = Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, data);
    }

    public void Write(string rel, string text) => Write(rel, Encoding.UTF8.GetBytes(text));

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public static AssetCooker MakeCooker(string? cacheDir, PlatformProfile platform, JobScheduler jobs) =>
        new(ProcessorRegistry.CreateDefault(), platform, jobs, cacheDir);

    /// <summary>A 2x2 RGBA PNG (colour type 6, filter 0) built with the PNG test encoder.</summary>
    public static byte[] SmallPng() => AssetsPngTests.EncodePng(2, 2, 6, new byte[2 * 2 * 4], new[] { 0 });

    /// <summary>A mono 16-bit PCM WAVE file with <paramref name="samples"/> samples.</summary>
    public static byte[] Wav(int samples)
    {
        int dataLen = samples * 2;
        var b = new byte[12 + 24 + 8 + dataLen];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(b, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), (uint)(b.Length - 8));
        Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(b, 8);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(24), 8000);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(28), 16000);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(32), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(34), 16);
        Encoding.ASCII.GetBytes("data").CopyTo(b, 36);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(40), (uint)dataLen);
        for (int i = 0; i < samples; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(44 + i * 2), (short)(i * 100));
        }
        return b;
    }

    /// <summary>A minimal MagicaVoxel file: one 2x2x2 model with a single voxel.</summary>
    public static byte[] Vox()
    {
        var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("VOX "));
        new BinaryWriterLite(ms).U32(150);
        var size = new MemoryStream();
        var sw = new BinaryWriterLite(size);
        sw.U32(2); sw.U32(2); sw.U32(2);
        var xyzi = new MemoryStream();
        var xw = new BinaryWriterLite(xyzi);
        xw.U32(1); xw.Bytes(new byte[] { 0, 0, 0, 1 });
        var children = new MemoryStream();
        WriteChunk(children, "SIZE", size.ToArray(), Array.Empty<byte>());
        WriteChunk(children, "XYZI", xyzi.ToArray(), Array.Empty<byte>());
        WriteChunk(ms, "MAIN", Array.Empty<byte>(), children.ToArray());
        return ms.ToArray();
    }

    private static void WriteChunk(Stream s, string id, byte[] content, byte[] children)
    {
        s.Write(Encoding.ASCII.GetBytes(id));
        var w = new BinaryWriterLite(s);
        w.U32(content.Length);
        w.U32(children.Length);
        s.Write(content);
        s.Write(children);
    }

    internal sealed class BinaryWriterLite(Stream s)
    {
        public void U32(int v)
        {
            Span<byte> b = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)v);
            s.Write(b);
        }

        public void Bytes(byte[] v) => s.Write(v);
    }
}
