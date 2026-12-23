using System;
using System.Text;
using RedStrata.Assets.Pipeline.Cooking;

namespace RedStrata.Assets.Pipeline.Processors;

/// <summary>Shared helpers for built-in processors: failure reporting, little-endian reads and strict UTF-8.</summary>
internal static class ProcessorSupport
{
    internal static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    internal static AssetProcessException Fail(ProcessContext ctx, string message) =>
        new(ctx.RelativePath, message);

    internal static uint U32(ReadOnlySpan<byte> data, int offset) =>
        (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));

    internal static ushort U16(ReadOnlySpan<byte> data, int offset) =>
        (ushort)(data[offset] | (data[offset + 1] << 8));

    internal static void PutU32(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }

    internal static void PutU16(byte[] buffer, int offset, ushort value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
    }

    /// <summary>Decodes strict UTF-8, failing the asset on invalid sequences.</summary>
    internal static string DecodeUtf8(ProcessContext ctx, ReadOnlySpan<byte> data)
    {
        try
        {
            return StrictUtf8.GetString(data);
        }
        catch (DecoderFallbackException ex)
        {
            throw Fail(ctx, "source is not valid UTF-8: " + ex.Message);
        }
    }
}
