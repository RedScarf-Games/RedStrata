using RedStrata.Assets.Images;

namespace RedStrata.Assets.Pipeline.Images;

/// <summary>Encodes an RGBA image stack into a cooked texture payload (TEX format).</summary>
public interface ITextureEncoder
{
    /// <summary>Format identifier written to the TEX header (1 = RGBA8).</summary>
    byte FormatId { get; }

    byte[] Encode(RgbaImage image, bool srgb);
}
