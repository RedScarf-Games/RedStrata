using System.Collections.Generic;
using RedStrata.Assets;

namespace RedStrata.Assets.Pipeline.Cooking;

/// <summary>Converts one source file into its cooked payload.</summary>
public interface IAssetProcessor
{
    /// <summary>Stable processor identifier, part of the cache key.</summary>
    string Id { get; }

    /// <summary>Bump when the output changes for identical input.</summary>
    int Version { get; }

    /// <summary>Processor settings string, part of the cache key.</summary>
    string Settings { get; }

    /// <summary>Lowercase extensions including the dot. The longest matching suffix wins (for example ".texarray.json" before ".json").</summary>
    IReadOnlyList<string> Extensions { get; }

    /// <summary>FourCC written into the pack entry.</summary>
    uint FourCC { get; }

    /// <summary>Produces the uncompressed cooked payload. Files read through the context are recorded as dependencies.</summary>
    byte[] Process(ProcessContext context);
}
