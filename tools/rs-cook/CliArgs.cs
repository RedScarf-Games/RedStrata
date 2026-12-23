using System;
using System.Collections.Generic;

namespace RedStrata.Cook;

/// <summary>Raised for malformed command lines. Maps to exit code 2.</summary>
internal sealed class UsageException : Exception
{
    public UsageException(string message) : base(message)
    {
    }
}

/// <summary>Hand-written argument parser: positionals, <c>--name value</c> / <c>--name=value</c> options and flags.</summary>
internal sealed class CliArgs
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly HashSet<string> _flags = new(StringComparer.Ordinal);

    public List<string> Positional { get; } = new();

    public bool HasFlag(string name) => _flags.Contains(name);

    public string? Get(string name) => _values.TryGetValue(name, out string? v) ? v : null;

    /// <summary>Parses tokens after the command name. Unknown options are usage errors.</summary>
    public static CliArgs Parse(string[] tokens, string[] valueOptions, string[] flagOptions)
    {
        var result = new CliArgs();
        for (int i = 0; i < tokens.Length; i++)
        {
            string t = tokens[i];
            if (!t.StartsWith("--", StringComparison.Ordinal))
            {
                result.Positional.Add(t);
                continue;
            }

            string name = t;
            string? inline = null;
            int eq = t.IndexOf('=', StringComparison.Ordinal);
            if (eq >= 0)
            {
                name = t.Substring(0, eq);
                inline = t.Substring(eq + 1);
            }

            if (Array.IndexOf(flagOptions, name) >= 0)
            {
                if (inline != null)
                {
                    throw new UsageException($"option '{name}' does not take a value");
                }
                result._flags.Add(name);
            }
            else if (Array.IndexOf(valueOptions, name) >= 0)
            {
                string value;
                if (inline != null)
                {
                    value = inline;
                }
                else if (i + 1 < tokens.Length)
                {
                    value = tokens[++i];
                }
                else
                {
                    throw new UsageException($"option '{name}' requires a value");
                }
                if (value.Length == 0)
                {
                    throw new UsageException($"option '{name}' requires a non-empty value");
                }
                result._values[name] = value;
            }
            else
            {
                throw new UsageException($"unknown option '{name}'");
            }
        }
        return result;
    }
}
