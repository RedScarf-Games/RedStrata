namespace RedStrata.Server.Config;

/// <summary>Severity of a configuration diagnostic.</summary>
public enum ConfigSeverity
{
    /// <summary>Informational; the configuration still loads.</summary>
    Warning,

    /// <summary>The configuration is rejected.</summary>
    Error,
}

/// <summary>A configuration problem located by JSON path, for example <c>$.mcp.loopbackOnly</c>.</summary>
/// <param name="Severity">Whether the problem blocks loading.</param>
/// <param name="Path">JSON path of the offending value; <c>$</c> is the document root.</param>
/// <param name="Message">Human-readable description.</param>
public readonly record struct ConfigDiagnostic(ConfigSeverity Severity, string Path, string Message)
{
    /// <inheritdoc/>
    public override string ToString() =>
        (Severity == ConfigSeverity.Error ? "error" : "warning") + ": " + Path + ": " + Message;
}
