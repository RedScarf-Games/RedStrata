using System.Collections.Generic;
using RedStrata.Assets;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Assets.Images;
using RedStrata.Assets.Pipeline.Images;

namespace RedStrata.Assets.Pipeline.Processors;

/// <summary>Converts a PNG into a cooked RGBA8 texture. ".png" is sRGB, ".lin.png" is linear.</summary>
public sealed class PngTextureProcessor : IAssetProcessor
{
    /// <summary>A single texture may be as large as the texture loader accepts, above the decoder's default.</summary>
    private const long MaxPixels = 16384L * 16384;

    private readonly bool _srgb;
    private readonly string[] _extensions;

    public PngTextureProcessor(bool srgb)
    {
        _srgb = srgb;
        _extensions = [srgb ? ".png" : ".lin.png"];
    }

    public string Id => _srgb ? "png-texture-srgb" : "png-texture-linear";
    public int Version => 1;
    public string Settings => _srgb ? "srgb=1" : "srgb=0";
    public IReadOnlyList<string> Extensions => _extensions;
    public uint FourCC => AssetTypes.Texture;

    public byte[] Process(ProcessContext context)
    {
        RgbaImage image;
        try
        {
            image = Png.Decode(context.Source, MaxPixels);
        }
        catch (System.Exception ex) when (ex is not AssetProcessException)
        {
            throw new AssetProcessException(context.RelativePath, "PNG decode failed: " + ex.Message, ex);
        }
        return new Rgba8Encoder().Encode(image, _srgb);
    }
}
