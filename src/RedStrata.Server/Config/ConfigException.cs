using System;
using System.Collections.Generic;
using System.Text;

namespace RedStrata.Server.Config;

/// <summary>Thrown when a server configuration contains one or more error diagnostics.</summary>
public sealed class ConfigException : Exception
{
    /// <summary>Creates the exception from the full diagnostic list.</summary>
    /// <param name="diagnostics">All diagnostics; error entries are listed in the message.</param>
    public ConfigException(IReadOnlyList<ConfigDiagnostic> diagnostics)
        : base(BuildMessage(diagnostics))
    {
        Diagnostics = diagnostics;
    }

    /// <summary>All diagnostics produced while loading.</summary>
    public IReadOnlyList<ConfigDiagnostic> Diagnostics { get; }

    private static string BuildMessage(IReadOnlyList<ConfigDiagnostic> diagnostics)
    {
        var sb = new StringBuilder("server configuration is invalid:");
        foreach (ConfigDiagnostic d in diagnostics)
        {
            if (d.Severity == ConfigSeverity.Error)
            {
                sb.Append("\n  ").Append(d.ToString());
            }
        }
        return sb.ToString();
    }
}
