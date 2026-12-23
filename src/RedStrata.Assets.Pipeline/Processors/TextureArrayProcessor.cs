using System;
using System.Collections.Generic;
using System.Text.Json;
using RedStrata.Assets;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Assets.Images;
using RedStrata.Assets.Pipeline.Images;

namespace RedStrata.Assets.Pipeline.Processors;

/// <summary>Builds a texture array from a ".texarray.json" manifest: {"layers":["a.png",...],"srgb":true}.</summary>
public sealed class TextureArrayProcessor : IAssetProcessor
{
    private const int MaxLayers = 65535;
    private static readonly string[] Exts = [".texarray.json"];

    public string Id => "texarray";
    public int Version => 1;
    public string Settings => "";
    public IReadOnlyList<string> Extensions => Exts;
    public uint FourCC => AssetTypes.Texture;

    public byte[] Process(ProcessContext context)
    {
        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 64 };
        using JsonDocument doc = ParseManifest(context, options);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw ProcessorSupport.Fail(context, "manifest root must be an object");

        bool srgb = true;
        if (root.TryGetProperty("srgb", out JsonElement srgbElement))
        {
            if (srgbElement.ValueKind == JsonValueKind.True) srgb = true;
            else if (srgbElement.ValueKind == JsonValueKind.False) srgb = false;
            else throw ProcessorSupport.Fail(context, "\"srgb\" must be a boolean");
        }

        if (!root.TryGetProperty("layers", out JsonElement layersElement) || layersElement.ValueKind != JsonValueKind.Array)
            throw ProcessorSupport.Fail(context, "manifest needs a \"layers\" array");

        int layerCount = layersElement.GetArrayLength();
        if (layerCount < 1 || layerCount > MaxLayers)
            throw ProcessorSupport.Fail(context, $"layer count {layerCount} out of range 1..{MaxLayers}");

        int width = 0;
        int height = 0;
        int layerBytes = 0;
        byte[] pixels = [];
        int index = 0;
        foreach (JsonElement layer in layersElement.EnumerateArray())
        {
            if (layer.ValueKind != JsonValueKind.String)
                throw ProcessorSupport.Fail(context, "layer entries must be strings");
            string? path = layer.GetString();
            if (string.IsNullOrEmpty(path))
                throw ProcessorSupport.Fail(context, "layer path is empty");

            byte[] png = context.ReadDependency(ProcessContext.ResolveRelative(context.RelativePath, path));
            // Checked with the header first, so a small file cannot make the cooker decode more than fits a texture.
            if (Png.TryReadSize(png, out int headerWidth, out int headerHeight)) CheckSize(headerWidth, headerHeight);
            RgbaImage image;
            try
            {
                image = Png.Decode(png);
            }
            catch (Exception ex) when (ex is not AssetProcessException)
            {
                throw new AssetProcessException(context.RelativePath, $"layer '{path}' failed to decode: {ex.Message}", ex);
            }
            CheckSize(image.Width, image.Height);
            if (index == 0)
            {
                (width, height) = (image.Width, image.Height);
                layerBytes = width * height * 4;
                pixels = new byte[layerBytes * layerCount];
            }
            image.Pixels.AsSpan(0, layerBytes).CopyTo(pixels.AsSpan(index * layerBytes));
            index++;

            void CheckSize(int w, int h)
            {
                if ((long)w * h * 4 * layerCount > int.MaxValue)
                    throw ProcessorSupport.Fail(context, $"{layerCount} layers of {w}x{h} are too large for one texture");
                if (index > 0 && (w != width || h != height))
                    throw ProcessorSupport.Fail(context, $"layer '{path}' is {w}x{h}, expected {width}x{height}");
            }
        }

        return new Rgba8Encoder().Encode(new RgbaImage(width, height, layerCount, pixels), srgb);
    }

    private static JsonDocument ParseManifest(ProcessContext context, JsonDocumentOptions options)
    {
        try
        {
            return JsonDocument.Parse(context.Source, options);
        }
        catch (JsonException ex)
        {
            throw new AssetProcessException(context.RelativePath, "invalid manifest JSON: " + ex.Message, ex);
        }
    }
}
