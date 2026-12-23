using System;
using System.Text;

namespace RedStrata.Content.Localization;

/// <summary>
/// Minimal message formatting. Positional <c>{0}</c>, <c>{1}</c>... and named <c>{name}</c> placeholders are replaced;
/// <c>{{</c> and <c>}}</c> produce literal braces. Unknown or malformed placeholders are copied unchanged.
/// </summary>
public static class MessageFormat
{
    /// <summary>Formats with positional arguments.</summary>
    public static string Format(string pattern, ReadOnlySpan<string> args)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var sb = new StringBuilder(pattern.Length + 16);
        int i = 0;
        while (i < pattern.Length)
        {
            char c = pattern[i];
            if (c == '{' && i + 1 < pattern.Length && pattern[i + 1] == '{') { sb.Append('{'); i += 2; continue; }
            if (c == '}' && i + 1 < pattern.Length && pattern[i + 1] == '}') { sb.Append('}'); i += 2; continue; }
            if (c == '{' && TryReadPlaceholder(pattern, i, out int end, out string token))
            {
                if (int.TryParse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int index)
                    && index >= 0 && index < args.Length)
                {
                    sb.Append(args[index]);
                }
                else
                {
                    sb.Append(pattern, i, end - i + 1);
                }
                i = end + 1;
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    /// <summary>Formats with named arguments.</summary>
    public static string FormatNamed(string pattern, ReadOnlySpan<(string Name, string Value)> args)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var sb = new StringBuilder(pattern.Length + 16);
        int i = 0;
        while (i < pattern.Length)
        {
            char c = pattern[i];
            if (c == '{' && i + 1 < pattern.Length && pattern[i + 1] == '{') { sb.Append('{'); i += 2; continue; }
            if (c == '}' && i + 1 < pattern.Length && pattern[i + 1] == '}') { sb.Append('}'); i += 2; continue; }
            if (c == '{' && TryReadPlaceholder(pattern, i, out int end, out string token))
            {
                bool found = false;
                for (int a = 0; a < args.Length; a++)
                {
                    if (string.Equals(args[a].Name, token, StringComparison.Ordinal))
                    {
                        sb.Append(args[a].Value);
                        found = true;
                        break;
                    }
                }
                if (!found) sb.Append(pattern, i, end - i + 1);
                i = end + 1;
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    private static bool TryReadPlaceholder(string pattern, int start, out int end, out string token)
    {
        end = -1;
        token = string.Empty;
        int close = pattern.IndexOf('}', start + 1);
        if (close < 0 || close - start - 1 is < 1 or > 64) return false;
        for (int k = start + 1; k < close; k++)
        {
            char ch = pattern[k];
            if (!(char.IsAsciiLetterOrDigit(ch) || ch == '_')) return false;
        }
        end = close;
        token = pattern.Substring(start + 1, close - start - 1);
        return true;
    }
}
