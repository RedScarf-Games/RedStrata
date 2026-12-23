using System;
using System.Collections.Generic;

namespace RedStrata.Content;

/// <summary>Severity of a content diagnostic.</summary>
public enum DiagnosticSeverity : byte
{
    /// <summary>Informational note.</summary>
    Info = 0,
    /// <summary>Content was accepted but something looks wrong.</summary>
    Warning = 1,
    /// <summary>Content was rejected or could not be loaded.</summary>
    Error = 2,
}

/// <summary>One diagnostic message about content.</summary>
/// <param name="Severity">How serious the problem is.</param>
/// <param name="File">Source file (pack-relative path) or empty.</param>
/// <param name="JsonPath">JSON path within the file, such as <c>$.flags[2]</c>, or empty.</param>
/// <param name="Message">Human-readable message.</param>
public readonly record struct ContentDiagnostic(DiagnosticSeverity Severity, string File, string JsonPath, string Message);

/// <summary>
/// Collects content problems. Loading never throws on bad content; it records a diagnostic and continues.
/// The number of stored items is capped; <see cref="ErrorCount"/> still counts all errors.
/// </summary>
public sealed class ContentDiagnostics
{
    /// <summary>Maximum number of stored diagnostics.</summary>
    public const int MaxItems = 1024;

    private readonly List<ContentDiagnostic> _items = new();

    /// <summary>File currently being processed; used as the default file for new diagnostics.</summary>
    public string CurrentFile { get; set; } = string.Empty;

    /// <summary>Number of error-severity diagnostics, including those beyond the storage cap.</summary>
    public int ErrorCount { get; private set; }

    /// <summary>Number of warning-severity diagnostics, including those beyond the storage cap.</summary>
    public int WarningCount { get; private set; }

    /// <summary>True when at least one error was recorded.</summary>
    public bool HasErrors => ErrorCount > 0;

    /// <summary>True when diagnostics were dropped because the cap was reached.</summary>
    public bool Truncated { get; private set; }

    /// <summary>Stored diagnostics in the order they were added.</summary>
    public IReadOnlyList<ContentDiagnostic> Items => _items;

    /// <summary>Adds a diagnostic. An empty <paramref name="file"/> uses <see cref="CurrentFile"/>.</summary>
    public void Add(DiagnosticSeverity severity, string file, string jsonPath, string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (severity == DiagnosticSeverity.Error)
        {
            ErrorCount++;
        }
        else if (severity == DiagnosticSeverity.Warning)
        {
            WarningCount++;
        }
        if (_items.Count >= MaxItems)
        {
            Truncated = true;
            return;
        }
        _items.Add(new ContentDiagnostic(severity, string.IsNullOrEmpty(file) ? CurrentFile : file, jsonPath ?? string.Empty, message));
    }

    /// <summary>Adds an error.</summary>
    public void Error(string jsonPath, string message) => Add(DiagnosticSeverity.Error, string.Empty, jsonPath, message);

    /// <summary>Adds a warning.</summary>
    public void Warning(string jsonPath, string message) => Add(DiagnosticSeverity.Warning, string.Empty, jsonPath, message);
}
