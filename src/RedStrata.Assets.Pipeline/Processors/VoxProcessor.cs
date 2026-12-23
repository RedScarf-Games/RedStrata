using System;
using System.Collections.Generic;
using RedStrata.Assets;
using RedStrata.Assets.Pipeline.Cooking;

namespace RedStrata.Assets.Pipeline.Processors;

/// <summary>
/// Converts the first MagicaVoxel SIZE/XYZI model to the cooked XVM layout. Palette entry c (1..255) is
/// the RGBA chunk entry c-1 when present, otherwise a grey ramp; entry 0 is transparent.
/// </summary>
public sealed class VoxProcessor : IAssetProcessor
{
    private const int MaxVoxels = 1 << 20;
    private const int MaxSize = 256;
    private static readonly string[] Exts = [".vox"];

    public string Id => "vox-model";
    public int Version => 1;
    public string Settings => "";
    public IReadOnlyList<string> Extensions => Exts;
    public uint FourCC => AssetTypes.VoxelModel;

    public byte[] Process(ProcessContext context)
    {
        ReadOnlySpan<byte> d = context.Source;
        if (d.Length < 20 || d[0] != 'V' || d[1] != 'O' || d[2] != 'X' || d[3] != ' ')
            throw ProcessorSupport.Fail(context, "not a MagicaVoxel file");
        if (!IsId(d, 8, "MAIN"))
            throw ProcessorSupport.Fail(context, "missing MAIN chunk");

        long mainContent = ProcessorSupport.U32(d, 12);
        long mainChildren = ProcessorSupport.U32(d, 16);
        long pos = 20 + mainContent;
        long end = pos + mainChildren;
        if (end > d.Length)
            throw ProcessorSupport.Fail(context, "MAIN children exceed file size");

        int sx = -1, sy = -1, sz = -1;
        int voxelBody = -1;
        int voxelCount = 0;
        int rgbaBody = -1;

        while (pos + 12 <= end)
        {
            int p = (int)pos;
            long contentSize = ProcessorSupport.U32(d, p + 4);
            long childrenSize = ProcessorSupport.U32(d, p + 8);
            long body = pos + 12;
            if (body + contentSize + childrenSize > end)
                throw ProcessorSupport.Fail(context, "chunk exceeds its parent");
            int b = (int)body;

            if (IsId(d, p, "SIZE") && sx < 0)
            {
                if (contentSize != 12) throw ProcessorSupport.Fail(context, "SIZE chunk has wrong size");
                sx = (int)ProcessorSupport.U32(d, b);
                sy = (int)ProcessorSupport.U32(d, b + 4);
                sz = (int)ProcessorSupport.U32(d, b + 8);
                if (sx < 1 || sy < 1 || sz < 1 || sx > MaxSize || sy > MaxSize || sz > MaxSize)
                    throw ProcessorSupport.Fail(context, $"model size {sx}x{sy}x{sz} out of range 1..{MaxSize}");
            }
            else if (IsId(d, p, "XYZI") && sx >= 0 && voxelBody < 0)
            {
                uint n = ProcessorSupport.U32(d, b);
                if (n > MaxVoxels || n > (long)sx * sy * sz)
                    throw ProcessorSupport.Fail(context, $"voxel count {n} exceeds limits");
                if (contentSize != 4 + 4L * n)
                    throw ProcessorSupport.Fail(context, "XYZI chunk size does not match voxel count");
                voxelBody = b + 4;
                voxelCount = (int)n;
            }
            else if (IsId(d, p, "RGBA") && rgbaBody < 0)
            {
                if (contentSize != 1024) throw ProcessorSupport.Fail(context, "RGBA chunk must hold 256 entries");
                rgbaBody = b;
            }

            pos = body + contentSize + childrenSize;
        }

        if (sx < 0 || voxelBody < 0)
            throw ProcessorSupport.Fail(context, "no SIZE/XYZI model found");

        long total = 16L + 1024 + 8L * voxelCount;
        var output = new byte[total];
        ProcessorSupport.PutU16(output, 0, (ushort)sx);
        ProcessorSupport.PutU16(output, 2, (ushort)sy);
        ProcessorSupport.PutU16(output, 4, (ushort)sz);
        ProcessorSupport.PutU32(output, 8, (uint)voxelCount);

        for (int c = 1; c < 256; c++)
        {
            int dst = 16 + c * 4;
            if (rgbaBody >= 0)
            {
                int src = rgbaBody + (c - 1) * 4;
                output[dst] = d[src];
                output[dst + 1] = d[src + 1];
                output[dst + 2] = d[src + 2];
                output[dst + 3] = d[src + 3];
            }
            else
            {
                output[dst] = (byte)c;
                output[dst + 1] = (byte)c;
                output[dst + 2] = (byte)c;
                output[dst + 3] = 255;
            }
        }

        int outPos = 16 + 1024;
        for (int i = 0; i < voxelCount; i++)
        {
            int s = voxelBody + i * 4;
            int x = d[s], y = d[s + 1], z = d[s + 2];
            if (x >= sx || y >= sy || z >= sz)
                throw ProcessorSupport.Fail(context, $"voxel ({x},{y},{z}) outside model bounds");
            ProcessorSupport.PutU16(output, outPos, (ushort)x);
            ProcessorSupport.PutU16(output, outPos + 2, (ushort)y);
            ProcessorSupport.PutU16(output, outPos + 4, (ushort)z);
            output[outPos + 6] = d[s + 3];
            output[outPos + 7] = 0;
            outPos += 8;
        }
        return output;
    }

    private static bool IsId(ReadOnlySpan<byte> d, int offset, string id) =>
        d[offset] == id[0] && d[offset + 1] == id[1] && d[offset + 2] == id[2] && d[offset + 3] == id[3];
}
