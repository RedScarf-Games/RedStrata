using System;
using System.Collections.Generic;
using RedStrata.Assets.Pipeline.Processors;

namespace RedStrata.Assets.Pipeline.Cooking;

/// <summary>Maps file extensions to processors. Lookup is by the longest matching suffix.</summary>
public sealed class ProcessorRegistry
{
    private readonly Dictionary<string, IAssetProcessor> _byExtension = new(StringComparer.Ordinal);

    /// <summary>Registers a processor for each of its extensions. Duplicate extensions throw.</summary>
    public void Register(IAssetProcessor processor)
    {
        ArgumentNullException.ThrowIfNull(processor);
        foreach (string ext in processor.Extensions)
        {
            string key = ext.ToLowerInvariant();
            if (!key.StartsWith('.') || key.Length < 2)
            {
                throw new ArgumentException($"Invalid extension '{ext}'.", nameof(processor));
            }

            if (_byExtension.ContainsKey(key))
            {
                throw new InvalidOperationException($"Extension '{key}' already has a processor.");
            }

            _byExtension[key] = processor;
        }
    }

    /// <summary>Finds the processor for a source-relative path, or null if the file type is not cooked.</summary>
    public IAssetProcessor? Find(string relativePath)
    {
        int slash = relativePath.LastIndexOf('/');
        string name = (slash < 0 ? relativePath : relativePath[(slash + 1)..]).ToLowerInvariant();
        for (int i = 1; i < name.Length; i++)
        {
            if (name[i] == '.' && _byExtension.TryGetValue(name[i..], out IAssetProcessor? processor))
            {
                return processor;
            }
        }

        return null;
    }

    /// <summary>Registry with every built-in processor.</summary>
    public static ProcessorRegistry CreateDefault()
    {
        var registry = new ProcessorRegistry();
        registry.Register(new PngTextureProcessor(srgb: true));
        registry.Register(new PngTextureProcessor(srgb: false));
        registry.Register(new TextureArrayProcessor());
        registry.Register(new VoxProcessor());
        registry.Register(new GlbProcessor());
        registry.Register(new WavProcessor());
        registry.Register(new JsonProcessor());
        registry.Register(new GlslProcessor());
        registry.Register(new FtlProcessor());
        registry.Register(new FontProcessor());
        registry.Register(new RawProcessor());
        return registry;
    }
}
