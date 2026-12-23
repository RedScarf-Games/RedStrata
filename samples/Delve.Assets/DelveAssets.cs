using System;
using System.IO;
using RedStrata.Assets;
using RedStrata.Core.IO;
using RedStrata.Core.Serialization;

namespace Delve.Assets;

/// <summary>The textures and sounds of the game, from a cooked pak or generated.</summary>
public sealed class DelveAssets
{
    /// <summary>Pak path of the cooked texture array.</summary>
    public const string AtlasPath = "textures/atlas.texarray.json";

    private readonly PcmAudioData[] _sounds;

    private DelveAssets(TextureData atlas, PcmAudioData[] sounds)
    {
        Atlas = atlas;
        _sounds = sounds;
    }

    /// <summary>One layer per name in <see cref="DelveAtlas.Layers"/>.</summary>
    public TextureData Atlas { get; }

    /// <summary>A sound by its name from <see cref="DelveSounds.Names"/>.</summary>
    public PcmAudioData Sound(string name)
    {
        int index = Array.IndexOf(DelveSounds.Names, name);
        return index >= 0 ? _sounds[index] : throw new ArgumentException("Unknown sound '" + name + "'.", nameof(name));
    }

    /// <summary>Reads a cooked pak.</summary>
    /// <param name="pakPath">Path of the pak in <paramref name="files"/>.</param>
    /// <param name="files">Null: the physical file system.</param>
    /// <exception cref="WireFormatException">The pak is damaged or was made for another version of the game.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    public static DelveAssets Load(string pakPath, IFileSystem? files = null)
    {
        using AssetPack pack = AssetPack.Open(pakPath, files);
        TextureData atlas = pack.LoadTexture(AtlasPath);
        if (atlas.Layers != DelveAtlas.Layers.Length || atlas.Width != DelveAtlas.Size || atlas.Height != DelveAtlas.Size)
        {
            throw new WireFormatException($"The atlas has {atlas.Layers} layers of {atlas.Width}x{atlas.Height}, not {DelveAtlas.Layers.Length} of {DelveAtlas.Size}x{DelveAtlas.Size}.");
        }

        var sounds = new PcmAudioData[DelveSounds.Names.Length];
        for (int i = 0; i < sounds.Length; i++)
        {
            sounds[i] = pack.LoadSound(DelveSounds.Names[i] + ".wav");
        }

        return new DelveAssets(atlas, sounds);
    }

    /// <summary>Paints and synthesises everything. The atlas has no mips.</summary>
    public static DelveAssets Generate()
    {
        DelveSoundBank bank = DelveSoundBank.Build();
        var sounds = new PcmAudioData[bank.Count];
        for (int i = 0; i < sounds.Length; i++)
        {
            sounds[i] = PcmAudioData.FromSamples(bank.Samples(i), 1, DelveSounds.SampleRate);
        }

        return new DelveAssets(TextureData.FromLayers(DelveAtlas.Size, DelveAtlas.Size, DelveAssetSet.Build().Rgba, srgb: true), sounds);
    }
}
