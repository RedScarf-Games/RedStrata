using System;
using System.Collections.Generic;
using System.Text.Json;
using RedStrata.Content.Packs;

namespace RedStrata.Content.Localization;

/// <summary>
/// Flat string tables from <c>lang/&lt;locale&gt;.json</c> in each pack. Later packs override earlier ones.
/// Lookup falls back from <c>de-AT</c> to <c>de</c> to <see cref="DefaultLocale"/>.
/// </summary>
public sealed class Localizer
{
    /// <summary>Locale used as the final fallback.</summary>
    public const string DefaultLocale = "en";

    /// <summary>Maximum number of distinct missing keys recorded.</summary>
    public const int MaxMissingKeys = 256;

    private const int MaxFileBytes = 1 << 20;
    private const int MaxEntriesPerFile = 1 << 14;
    private const int MaxKeyLength = 256;
    private const int MaxValueLength = 4096;
    private const int MaxLocaleLength = 16;

    private readonly Dictionary<string, Dictionary<string, string>> _tables = new(StringComparer.Ordinal);
    private readonly List<string> _missing = new();
    private readonly HashSet<string> _missingSet = new(StringComparer.Ordinal);

    /// <summary>Keys requested but not found in any locale of the chain (bounded to <see cref="MaxMissingKeys"/>).</summary>
    public IReadOnlyList<string> MissingKeys => _missing;

    /// <summary>Loads string tables from every pack in order, so later packs override earlier entries.</summary>
    public static Localizer FromPacks(PackSet packs, ContentDiagnostics diag)
    {
        ArgumentNullException.ThrowIfNull(packs);
        ArgumentNullException.ThrowIfNull(diag);
        var loc = new Localizer();
        foreach (ContentPack pack in packs.Packs)
        {
            foreach (string file in pack.Source.ListFiles())
            {
                if (!file.StartsWith("lang/", StringComparison.Ordinal) || !file.EndsWith(".json", StringComparison.Ordinal)) continue;
                string locale = file.Substring(5, file.Length - 10);
                if (locale.Length == 0 || locale.Contains('/') || !IsValidLocale(locale))
                {
                    diag.Add(DiagnosticSeverity.Error, file, "", "invalid locale file name");
                    continue;
                }
                diag.CurrentFile = file;
                loc.LoadFile(pack, file, locale, diag);
            }
        }
        return loc;
    }

    /// <summary>Adds entries for a locale directly (later calls override earlier keys).</summary>
    public void AddEntry(string locale, string key, string value)
    {
        ArgumentNullException.ThrowIfNull(locale);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        if (!_tables.TryGetValue(locale, out Dictionary<string, string>? table))
        {
            table = new Dictionary<string, string>(StringComparer.Ordinal);
            _tables[locale] = table;
        }
        table[key] = value;
    }

    /// <summary>Returns the translated string for <paramref name="key"/> following the fallback chain, or the key itself.</summary>
    public string Get(string locale, string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        foreach (string candidate in Chain(locale))
        {
            if (_tables.TryGetValue(candidate, out Dictionary<string, string>? table) && table.TryGetValue(key, out string? value))
                return value;
        }
        RecordMissing(key);
        return key;
    }

    /// <summary>Translates and formats with positional arguments.</summary>
    public string Format(string locale, string key, ReadOnlySpan<string> args) =>
        MessageFormat.Format(Get(locale, key), args);

    /// <summary>Translates and formats with named arguments.</summary>
    public string FormatNamed(string locale, string key, ReadOnlySpan<(string Name, string Value)> args) =>
        MessageFormat.FormatNamed(Get(locale, key), args);

    private void LoadFile(ContentPack pack, string file, string locale, ContentDiagnostics diag)
    {
        if (pack.Source.Length(file) > MaxFileBytes)
        {
            diag.Add(DiagnosticSeverity.Error, file, "", "language file exceeds 1 MiB");
            return;
        }
        try
        {
            using JsonDocument doc = JsonDocument.Parse(pack.Source.ReadFile(file), JsonReadOptions.Document);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                diag.Add(DiagnosticSeverity.Error, file, "", "language file must be a JSON object");
                return;
            }
            int count = 0;
            foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
            {
                if (++count > MaxEntriesPerFile) { diag.Error("", "too many entries"); break; }
                if (prop.Name.Length > MaxKeyLength) { diag.Error(prop.Name, "key too long"); continue; }
                if (prop.Value.ValueKind != JsonValueKind.String) { diag.Error(prop.Name, "value must be a string"); continue; }
                string value = prop.Value.GetString() ?? string.Empty;
                if (value.Length > MaxValueLength) { diag.Error(prop.Name, "value too long"); continue; }
                AddEntry(locale, prop.Name, value);
            }
        }
        catch (JsonException ex)
        {
            diag.Add(DiagnosticSeverity.Error, file, "", "malformed JSON: " + ex.Message);
        }
    }

    private List<string> Chain(string locale)
    {
        var chain = new List<string>(3);
        if (!string.IsNullOrEmpty(locale) && IsValidLocale(locale))
        {
            string current = locale;
            while (true)
            {
                chain.Add(current);
                int dash = current.LastIndexOf('-');
                if (dash <= 0) break;
                current = current.Substring(0, dash);
            }
        }
        if (!chain.Contains(DefaultLocale)) chain.Add(DefaultLocale);
        return chain;
    }

    private void RecordMissing(string key)
    {
        if (_missing.Count >= MaxMissingKeys || !_missingSet.Add(key)) return;
        _missing.Add(key);
    }

    private static bool IsValidLocale(string locale)
    {
        if (locale.Length > MaxLocaleLength) return false;
        foreach (char c in locale)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_')) return false;
        }
        return true;
    }
}
