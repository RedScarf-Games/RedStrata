using System;
using System.Globalization;
using System.Text.Json;

namespace RedStrata.Mcp.Tools;

/// <summary>Thrown by argument accessors and tool code. Converted into an isError tool result, not a protocol error.</summary>
public sealed class McpArgumentException(string message) : Exception(message);

/// <summary>Read-only view of a tool call's arguments with validated accessors. Null and missing values count as absent.</summary>
public readonly struct McpArgs
{
    private readonly JsonElement _root;

    internal McpArgs(JsonElement root) => _root = root;

    /// <summary>The raw arguments object (Undefined when the client sent none).</summary>
    public JsonElement Raw => _root;

    /// <summary>True when the argument is present and non-null.</summary>
    public bool Has(string name) => TryGet(name, out _);

    /// <summary>Required string with a length bound.</summary>
    public string RequireString(string name, int maxLength = 4096)
    {
        if (!TryGet(name, out JsonElement v)) throw new McpArgumentException($"'{name}' is required.");
        return ReadString(name, v, maxLength);
    }

    /// <summary>Optional string with a length bound.</summary>
    public string OptionalString(string name, string defaultValue, int maxLength = 4096)
    {
        return TryGet(name, out JsonElement v) ? ReadString(name, v, maxLength) : defaultValue;
    }

    /// <summary>Optional string that must be one of <paramref name="allowed"/>.</summary>
    public string OptionalOneOf(string name, string defaultValue, params string[] allowed)
    {
        string value = OptionalString(name, defaultValue, 64);
        foreach (string a in allowed)
        {
            if (string.Equals(a, value, StringComparison.Ordinal)) return value;
        }
        throw new McpArgumentException($"'{name}' must be one of: {string.Join(", ", allowed)}.");
    }

    /// <summary>Required integer within [min, max].</summary>
    public int RequireInt(string name, int min, int max)
    {
        if (!TryGet(name, out JsonElement v)) throw new McpArgumentException($"'{name}' is required.");
        return ReadInt(name, v, min, max);
    }

    /// <summary>Optional integer within [min, max].</summary>
    public int OptionalInt(string name, int defaultValue, int min, int max)
    {
        return TryGet(name, out JsonElement v) ? ReadInt(name, v, min, max) : defaultValue;
    }

    /// <summary>Optional boolean.</summary>
    public bool OptionalBool(string name, bool defaultValue)
    {
        if (!TryGet(name, out JsonElement v)) return defaultValue;
        if (v.ValueKind == JsonValueKind.True) return true;
        if (v.ValueKind == JsonValueKind.False) return false;
        throw new McpArgumentException($"'{name}' must be a boolean.");
    }

    private bool TryGet(string name, out JsonElement value)
    {
        value = default;
        if (_root.ValueKind != JsonValueKind.Object) return false;
        if (!_root.TryGetProperty(name, out value)) return false;
        return value.ValueKind != JsonValueKind.Null;
    }

    private static string ReadString(string name, JsonElement v, int maxLength)
    {
        if (v.ValueKind != JsonValueKind.String) throw new McpArgumentException($"'{name}' must be a string.");
        string s = v.GetString()!;
        if (s.Length > maxLength) throw new McpArgumentException($"'{name}' exceeds {maxLength} characters.");
        return s;
    }

    private static int ReadInt(string name, JsonElement v, int min, int max)
    {
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out long value))
            throw new McpArgumentException($"'{name}' must be an integer.");
        if (value < min || value > max)
            throw new McpArgumentException($"'{name}' must be between {min.ToString(CultureInfo.InvariantCulture)} and {max.ToString(CultureInfo.InvariantCulture)}.");
        return (int)value;
    }
}
