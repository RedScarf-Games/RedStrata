using System;
using System.Text;
using RedStrata.Core.Serialization;

namespace RedStrata.Assets;

/// <summary>Stable 64-bit identity of an asset: XxHash64 of its normalized logical path.</summary>
public readonly record struct AssetId(ulong Value) : IComparable<AssetId>
{
    /// <summary>Computes the id of a logical path (case-insensitive, forward slashes).</summary>
    public static AssetId FromPath(string path)
    {
        string normalized = NormalizePath(path);
        int max = Encoding.UTF8.GetByteCount(normalized);
        if (max <= 512)
        {
            Span<byte> buffer = stackalloc byte[max];
            Encoding.UTF8.GetBytes(normalized, buffer);
            return new AssetId(XxHash64.Compute(buffer));
        }
        return new AssetId(XxHash64.Compute(Encoding.UTF8.GetBytes(normalized)));
    }

    /// <summary>Lowercase, forward-slash, relative form of a logical path.</summary>
    public static string NormalizePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        string p = path.Replace('\\', '/').Trim();
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        return p.TrimStart('/').ToLowerInvariant();
    }

    public int CompareTo(AssetId other) => Value.CompareTo(other.Value);

    public override string ToString() => Value.ToString("x16");
}
