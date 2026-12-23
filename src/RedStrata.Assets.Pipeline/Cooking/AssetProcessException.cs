using System;

namespace RedStrata.Assets.Pipeline.Cooking;

/// <summary>Raised when a source file cannot be converted.</summary>
public sealed class AssetProcessException : Exception
{
    public AssetProcessException(string assetPath, string message, Exception? inner = null)
        : base($"{assetPath}: {message}", inner)
    {
        AssetPath = assetPath;
    }

    /// <summary>Source-relative path of the failing asset.</summary>
    public string AssetPath { get; }
}
