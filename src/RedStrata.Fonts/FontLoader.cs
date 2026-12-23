using System;
using RedStrata.Assets;

namespace RedStrata.Fonts;

/// <summary>
/// Loads cooked fonts as <see cref="FontFile"/>; from a collection, its first face. Not one of the built-in loaders: a game calls
/// <c>manager.RegisterLoader(new FontLoader())</c>.
/// </summary>
public sealed class FontLoader : IAssetLoader<FontFile>
{
    public uint FourCC => AssetTypes.Font;

    public FontFile Parse(ReadOnlySpan<byte> data, AssetInfo info) => FontFile.Load(data);
}
