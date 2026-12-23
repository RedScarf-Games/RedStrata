using System.Collections.Generic;
using RedStrata.Assets;
using RedStrata.Assets.Pipeline.Cooking;

namespace RedStrata.Assets.Pipeline.Processors;

/// <summary>Passes ".bin" and ".raw" files through unchanged.</summary>
public sealed class RawProcessor : IAssetProcessor
{
    private static readonly string[] Exts = [".bin", ".raw"];

    public string Id => "raw";
    public int Version => 1;
    public string Settings => "";
    public IReadOnlyList<string> Extensions => Exts;
    public uint FourCC => AssetTypes.Raw;

    public byte[] Process(ProcessContext context) => context.Source;
}
