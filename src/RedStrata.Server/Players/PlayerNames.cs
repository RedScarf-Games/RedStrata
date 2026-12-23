using System;
using System.Globalization;
using System.Text;

namespace RedStrata.Server.Players;

/// <summary>
/// Rules for player names. A client chooses its name and the name goes into logs, error texts and answers to operators, so
/// nothing in one may look like the text around it.
/// </summary>
internal static class PlayerNames
{
    /// <summary>True when a name has no character that breaks a line, hides or turns the text around it.</summary>
    public static bool IsPlain(string name)
    {
        foreach (char c in name)
        {
            if (!IsPlain(c)) return false;
        }

        return true;
    }

    /// <summary>Appends a name in quotes, with a question mark for each character that does not belong in one.</summary>
    public static StringBuilder AppendQuoted(StringBuilder text, string name)
    {
        text.Append('"');
        foreach (char c in name) text.Append(IsPlain(c) && c != '"' ? c : '?');
        return text.Append('"');
    }

    /// <summary>The name as <see cref="AppendQuoted"/> writes it.</summary>
    public static string Quoted(string name) => AppendQuoted(new StringBuilder(name.Length + 2), name).ToString();

    /// <summary>Joiners stay, because emoji are made of them.</summary>
    private static bool IsPlain(char c) => char.GetUnicodeCategory(c) switch
    {
        UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator => false,
        UnicodeCategory.Format => c is '\u200C' or '\u200D',
        _ => true,
    };
}
