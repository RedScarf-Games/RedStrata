using RedStrata.Assets;

namespace RedStrata.Assets.Pipeline.Cooking;

/// <summary>Per-target cook settings. The profile name and compression are part of every cache key.</summary>
public sealed record PlatformProfile(string Name, PakCompression Compression)
{
    /// <summary>Desktop builds: uncompressed blobs for fastest mapped reads.</summary>
    public static readonly PlatformProfile Desktop = new("desktop", PakCompression.None);

    /// <summary>Android builds: Brotli to keep APK and storage size down.</summary>
    public static readonly PlatformProfile Android = new("android", PakCompression.Brotli);

    /// <summary>Switch builds: uncompressed; the console storage layer compresses at package time.</summary>
    public static readonly PlatformProfile Switch = new("switch", PakCompression.None);

    /// <summary>Looks up a profile by name (desktop, android, switch). Returns null for unknown names.</summary>
    public static PlatformProfile? Find(string name) => name switch
    {
        "desktop" => Desktop,
        "android" => Android,
        "switch" => Switch,
        _ => null,
    };
}
