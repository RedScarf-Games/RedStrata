using System;
using System.Collections.Generic;
using System.Text.Json;

namespace RedStrata.Server.Config;

/// <summary>Typed, path-aware accessors over a parsed JSON object. Problems are appended to <see cref="Diagnostics"/>.</summary>
internal sealed class ConfigReader
{
    private readonly List<ConfigDiagnostic> _diags = new();

    /// <summary>Diagnostics collected so far.</summary>
    public List<ConfigDiagnostic> Diagnostics => _diags;

    /// <summary>Child JSON path.</summary>
    public static string Child(string path, string key) => path + "." + key;

    public void Error(string path, string message) => _diags.Add(new ConfigDiagnostic(ConfigSeverity.Error, path, message));

    public void Warn(string path, string message) => _diags.Add(new ConfigDiagnostic(ConfigSeverity.Warning, path, message));

    /// <summary>Warns about every key of <paramref name="obj"/> not listed in <paramref name="known"/>.</summary>
    public void CheckKeys(JsonElement obj, string path, params string[] known)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (Array.IndexOf(known, prop.Name) < 0)
            {
                Warn(Child(path, prop.Name), "unknown key '" + prop.Name + "' ignored");
            }
        }
    }

    /// <summary>Returns the object-valued member, or null when absent or not an object (an error is reported).</summary>
    public JsonElement? Object(JsonElement obj, string path, string key)
    {
        if (!obj.TryGetProperty(key, out JsonElement v)) return null;
        if (v.ValueKind == JsonValueKind.Object) return v;
        Error(Child(path, key), "expected an object");
        return null;
    }

    public int Int(JsonElement obj, string path, string key, int min, int max, int def)
    {
        long v = Long(obj, path, key, min, max, def);
        return (int)v;
    }

    public long Long(JsonElement obj, string path, string key, long min, long max, long def)
    {
        if (!obj.TryGetProperty(key, out JsonElement v)) return def;
        string p = Child(path, key);
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out long x))
        {
            Error(p, "expected an integer");
            return def;
        }
        if (x < min || x > max)
        {
            Error(p, "must be between " + min + " and " + max + ", got " + x);
            return def;
        }
        return x;
    }

    public bool Bool(JsonElement obj, string path, string key, bool def)
    {
        if (!obj.TryGetProperty(key, out JsonElement v)) return def;
        if (v.ValueKind == JsonValueKind.True) return true;
        if (v.ValueKind == JsonValueKind.False) return false;
        Error(Child(path, key), "expected true or false");
        return def;
    }

    public string Str(JsonElement obj, string path, string key, int maxLength, string def)
    {
        if (!obj.TryGetProperty(key, out JsonElement v)) return def;
        string p = Child(path, key);
        if (v.ValueKind != JsonValueKind.String)
        {
            Error(p, "expected a string");
            return def;
        }
        string? s = v.GetString();
        if (string.IsNullOrWhiteSpace(s))
        {
            Error(p, "must not be empty");
            return def;
        }
        if (s.Length > maxLength)
        {
            Error(p, "must be at most " + maxLength + " characters");
            return def;
        }
        return s;
    }

    /// <summary>Reads an array of non-empty strings, bounded by count and length.</summary>
    public IReadOnlyList<string> StrArray(JsonElement obj, string path, string key, int maxCount, int maxLength)
    {
        if (!obj.TryGetProperty(key, out JsonElement arr)) return Array.Empty<string>();
        string p = Child(path, key);
        if (arr.ValueKind != JsonValueKind.Array)
        {
            Error(p, "expected an array of strings");
            return Array.Empty<string>();
        }
        var list = new List<string>();
        int index = 0;
        foreach (JsonElement item in arr.EnumerateArray())
        {
            string ip = p + "[" + index + "]";
            index++;
            if (list.Count >= maxCount)
            {
                Error(p, "must contain at most " + maxCount + " entries");
                break;
            }
            if (item.ValueKind != JsonValueKind.String)
            {
                Error(ip, "expected a string");
                continue;
            }
            string? s = item.GetString();
            if (string.IsNullOrWhiteSpace(s) || s.Length > maxLength)
            {
                Error(ip, "must be 1 to " + maxLength + " characters");
                continue;
            }
            list.Add(s);
        }
        return list;
    }

    /// <summary>Reads a seed: a non-negative integer, or a string hashed with <c>Hash64.Of</c>.</summary>
    public ulong Seed(JsonElement obj, string path, string key, ulong def)
    {
        if (!obj.TryGetProperty(key, out JsonElement v)) return def;
        string p = Child(path, key);
        if (v.ValueKind == JsonValueKind.Number)
        {
            if (v.TryGetUInt64(out ulong u)) return u;
            Error(p, "seed number must be an integer between 0 and " + ulong.MaxValue);
            return def;
        }
        if (v.ValueKind == JsonValueKind.String)
        {
            string? s = v.GetString();
            if (string.IsNullOrEmpty(s) || s.Length > 256)
            {
                Error(p, "seed string must be 1 to 256 characters");
                return def;
            }
            return RedStrata.Core.Determinism.Hash64.Of(s);
        }
        Error(p, "expected an integer or a string");
        return def;
    }
}
