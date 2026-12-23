using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using RedStrata.Assets;
using RedStrata.Assets.Pipeline.Cooking;

namespace RedStrata.Assets.Pipeline.Processors;

/// <summary>
/// Converts a static glTF 2.0 binary model (".glb") to the cooked <see cref="MeshAsset"/> layout. Supported: triangles,
/// positions, normals, one uv set, vertex colours, node transforms, base colour factor, one embedded PNG base colour
/// texture with KHR_texture_transform and a repeating sampler (or uv within 0..1), alpha modes OPAQUE and MASK, and
/// double-sided materials. Problems of a material that nothing places are ignored. A node scaled to zero on
/// all axes hides itself and its children. A node whose name starts with "solid:" is not drawn: its mesh has to be an
/// axis-aligned box after all transforms and becomes one of <see cref="MeshAsset.Solids"/>. Skins, animations, morph targets, other required extensions, alpha mode BLEND,
/// sparse accessors, other primitive modes and data referenced by URI are refused.
/// </summary>
public sealed partial class GlbProcessor : IAssetProcessor
{
    private static readonly string[] Exts = [".glb"];

    public string Id => "glb-mesh";
    public int Version => 2;
    public string Settings => "";
    public IReadOnlyList<string> Extensions => Exts;
    public uint FourCC => AssetTypes.Mesh;

    public byte[] Process(ProcessContext context) => Process(context, new GlbWork());

    /// <summary>As <see cref="Process(ProcessContext)"/>, counting the work done in <paramref name="work"/>.</summary>
    internal byte[] Process(ProcessContext context, GlbWork work)
    {
        try
        {
            using JsonDocument document = Open(context, out ReadOnlyMemory<byte> binary);
            return new Cook(context, document.RootElement, binary, work).Run();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // JsonDocument reports bad text in strings only when the string is read, as InvalidOperationException.
            throw new AssetProcessException(context.RelativePath, "invalid glTF JSON: " + Clean(ex.Message, 200), ex);
        }
    }

    /// <summary>Text from the file or from a parser, fit for an error message.</summary>
    private static string Clean(string text, int max = 64)
    {
        var result = new StringBuilder(Math.Min(text.Length, max));
        for (int i = 0; i < text.Length && result.Length < max; i++)
        {
            if (!char.IsControl(text[i])) result.Append(text[i]);
        }
        return result.ToString();
    }

    /// <summary>Splits the container into its JSON and binary chunks.</summary>
    private static JsonDocument Open(ProcessContext context, out ReadOnlyMemory<byte> binary)
    {
        const uint Magic = 0x46546C67, JsonChunk = 0x4E4F534A, BinChunk = 0x004E4942;
        ReadOnlySpan<byte> file = context.Source;
        if (file.Length < 20 || ProcessorSupport.U32(file, 0) != Magic)
            throw ProcessorSupport.Fail(context, "not a glTF binary file");
        if (ProcessorSupport.U32(file, 4) != 2)
            throw ProcessorSupport.Fail(context, $"glTF container version {ProcessorSupport.U32(file, 4)} is not supported, only 2");
        if (ProcessorSupport.U32(file, 8) != file.Length)
            throw ProcessorSupport.Fail(context, "declared length does not match the file size (truncated file?)");

        ReadOnlyMemory<byte> json = default;
        binary = default;
        int position = 12;
        for (int chunk = 0; position < file.Length; chunk++)
        {
            if (file.Length - position < 8) throw ProcessorSupport.Fail(context, "truncated chunk header");
            uint length = ProcessorSupport.U32(file, position);
            uint type = ProcessorSupport.U32(file, position + 4);
            position += 8;
            if (length > (uint)(file.Length - position)) throw ProcessorSupport.Fail(context, "chunk exceeds the file");

            if (chunk == 0)
            {
                if (type != JsonChunk) throw ProcessorSupport.Fail(context, "the first chunk is not JSON");
                if (length > MaxJsonBytes) throw ProcessorSupport.Fail(context, $"JSON chunk is larger than {MaxJsonBytes} bytes");
                json = context.Source.AsMemory(position, (int)length);
            }
            else if (type == JsonChunk || (type == BinChunk && chunk != 1))
            {
                throw ProcessorSupport.Fail(context, "repeated or misplaced chunk");
            }
            else if (type == BinChunk)
            {
                binary = context.Source.AsMemory(position, (int)length);
            }
            position += (int)length;
        }

        return JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
    }
}
