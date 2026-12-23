using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text.Json;
using RedStrata.Assets;
using RedStrata.Assets.Pipeline.Cooking;

namespace RedStrata.Assets.Pipeline.Processors;

/// <summary>Validates JSON (comments and trailing commas allowed) and writes it minified.</summary>
public sealed class JsonProcessor : IAssetProcessor
{
    private const int MaxBytes = 64 << 20;
    private static readonly string[] Exts = [".json"];

    public string Id => "json-minify";
    public int Version => 1;
    public string Settings => "";
    public IReadOnlyList<string> Extensions => Exts;
    public uint FourCC => AssetTypes.Json;

    public byte[] Process(ProcessContext context)
    {
        if (context.Source.Length > MaxBytes)
            throw ProcessorSupport.Fail(context, "JSON exceeds 64 MiB");

        int offset = context.Source.Length >= 3 && context.Source[0] == 0xEF && context.Source[1] == 0xBB && context.Source[2] == 0xBF ? 3 : 0;
        ProcessorSupport.DecodeUtf8(context, new ReadOnlySpan<byte>(context.Source, offset, context.Source.Length - offset));

        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 64 };
        try
        {
            using JsonDocument doc = JsonDocument.Parse(new ReadOnlyMemory<byte>(context.Source, offset, context.Source.Length - offset), options);
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
            {
                doc.RootElement.WriteTo(writer);
            }
            return buffer.WrittenSpan.ToArray();
        }
        catch (JsonException ex)
        {
            throw new AssetProcessException(context.RelativePath, "invalid JSON: " + ex.Message, ex);
        }
    }
}
