using System;

namespace RedStrata.Content;

/// <summary>
/// A content identifier of the form <c>namespace:path</c>. Namespace characters are <c>[a-z0-9_.-]</c>;
/// path characters are <c>[a-z0-9_.-/]</c> with no leading, trailing or doubled slashes. Total length is at most 128.
/// </summary>
public readonly struct ResourceKey : IEquatable<ResourceKey>, IComparable<ResourceKey>
{
    /// <summary>Maximum total length of a key in characters.</summary>
    public const int MaxLength = 128;

    private readonly string? _value;
    private readonly int _separator;

    private ResourceKey(string value, int separator)
    {
        _value = value;
        _separator = separator;
    }

    /// <summary>The namespace part (before the colon).</summary>
    public string Namespace => _value is null ? string.Empty : _value.Substring(0, _separator);

    /// <summary>The path part (after the colon).</summary>
    public string Path => _value is null ? string.Empty : _value.Substring(_separator + 1);

    /// <summary>The full <c>namespace:path</c> string. Empty for default.</summary>
    public string Value => _value ?? string.Empty;

    /// <summary>True when this is a valid, non-default key.</summary>
    public bool IsValid => _value is not null;

    /// <summary>Parses a key; throws <see cref="FormatException"/> when invalid.</summary>
    public static ResourceKey Parse(string text)
    {
        if (!TryParse(text, out ResourceKey key))
        {
            throw new FormatException("Invalid resource key: '" + (text ?? "<null>") + "'.");
        }
        return key;
    }

    /// <summary>Builds a key from separate namespace and path parts.</summary>
    public static ResourceKey Create(string ns, string path)
    {
        ArgumentNullException.ThrowIfNull(ns);
        ArgumentNullException.ThrowIfNull(path);
        return Parse(ns + ":" + path);
    }

    /// <summary>Attempts to parse a key without throwing.</summary>
    public static bool TryParse(string? text, out ResourceKey key)
    {
        key = default;
        if (text is null || text.Length == 0 || text.Length > MaxLength)
        {
            return false;
        }
        int sep = text.IndexOf(':');
        if (sep <= 0 || sep != text.LastIndexOf(':') || sep == text.Length - 1)
        {
            return false;
        }
        if (!IsValidPart(text.AsSpan(0, sep), allowSlash: false, maxLength: 64))
        {
            return false;
        }
        ReadOnlySpan<char> path = text.AsSpan(sep + 1);
        if (path[0] == '/' || path[^1] == '/' || path.IndexOf("//".AsSpan()) >= 0)
        {
            return false;
        }
        if (HasDotSegment(path))
        {
            return false;
        }
        if (!IsValidPart(path, allowSlash: true, maxLength: MaxLength - sep - 1))
        {
            return false;
        }
        key = new ResourceKey(text, sep);
        return true;
    }

    /// <summary>True when any '/'-separated segment is "." or "..", which would escape a data directory.</summary>
    private static bool HasDotSegment(ReadOnlySpan<char> path)
    {
        while (true)
        {
            int slash = path.IndexOf('/');
            ReadOnlySpan<char> segment = slash < 0 ? path : path[..slash];
            if (segment.SequenceEqual("." ) || segment.SequenceEqual(".."))
            {
                return true;
            }
            if (slash < 0)
            {
                return false;
            }
            path = path[(slash + 1)..];
        }
    }

    private static bool IsValidPart(ReadOnlySpan<char> part, bool allowSlash, int maxLength)
    {
        if (part.Length == 0 || part.Length > maxLength)
        {
            return false;
        }
        for (int i = 0; i < part.Length; i++)
        {
            char c = part[i];
            bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-'
                      || (allowSlash && c == '/');
            if (!ok)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Ordinal equality.</summary>
    public bool Equals(ResourceKey other) => string.Equals(_value, other._value, StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is ResourceKey other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => _value is null ? 0 : StringComparer.Ordinal.GetHashCode(_value);

    /// <summary>Ordinal ordering over the full string.</summary>
    public int CompareTo(ResourceKey other) => string.CompareOrdinal(Value, other.Value);

    /// <inheritdoc />
    public override string ToString() => Value;

    /// <summary>Equality operator.</summary>
    public static bool operator ==(ResourceKey left, ResourceKey right) => left.Equals(right);

    /// <summary>Inequality operator.</summary>
    public static bool operator !=(ResourceKey left, ResourceKey right) => !left.Equals(right);
}
