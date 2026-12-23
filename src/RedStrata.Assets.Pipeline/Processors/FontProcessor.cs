using System.Collections.Generic;
using RedStrata.Assets;
using RedStrata.Assets.Pipeline.Cooking;
using RedStrata.Fonts;

namespace RedStrata.Assets.Pipeline.Processors;

/// <summary>Checks that the engine can read an OpenType or TrueType font and passes the file through unchanged.</summary>
public sealed class FontProcessor : IAssetProcessor
{
    private static readonly string[] Exts = [".otf", ".ttf", ".otc", ".ttc"];

    public string Id => "font";
    public int Version => 1;
    public string Settings => "";
    public IReadOnlyList<string> Extensions => Exts;
    public uint FourCC => AssetTypes.Font;

    public byte[] Process(ProcessContext context)
    {
        if (!FontFile.TryLoad(context.Source, out _, out string error))
        {
            throw new AssetProcessException(context.RelativePath, error);
        }

        return context.Source;
    }
}
