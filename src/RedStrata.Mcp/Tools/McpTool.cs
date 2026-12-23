using System;
using System.Threading;
using System.Threading.Tasks;
using RedStrata.Core.Diagnostics;
using RedStrata.Mcp.Protocol;
using RedStrata.Mcp.Schema;

namespace RedStrata.Mcp.Tools;

/// <summary>Tool handler. Receives validated-on-access arguments and a per-call context.</summary>
public delegate Task<McpToolResult> McpToolHandler(McpArgs args, McpToolContext context);

/// <summary>Per-call context: cancellation, a category-scoped logger and progress reporting.</summary>
public sealed class McpToolContext
{
    private readonly Action<double, double, string?>? _progress;

    internal McpToolContext(CancellationToken cancellationToken, Logger logger, Action<double, double, string?>? progress)
    {
        CancellationToken = cancellationToken;
        Logger = logger;
        _progress = progress;
    }

    /// <summary>Signalled when the client cancels the call, the request times out or the server stops.</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>Logger in the category "tool.&lt;name&gt;". Writes to the host's log sink, never to stdout.</summary>
    public Logger Logger { get; }

    /// <summary>Sends notifications/progress when the client supplied a progressToken; otherwise does nothing.</summary>
    public void ReportProgress(double progress, double total, string? message = null) => _progress?.Invoke(progress, total, message);
}

/// <summary>Result of a tool call. Use <see cref="Ok(string)"/> or <see cref="Error"/>.</summary>
public sealed class McpToolResult
{
    private McpToolResult(string text, string? structuredJson, bool isError)
    {
        Text = text;
        StructuredJson = structuredJson;
        IsError = isError;
    }

    /// <summary>Text content returned to the model.</summary>
    public string Text { get; }

    /// <summary>Optional structuredContent as a JSON object text (validated when created).</summary>
    public string? StructuredJson { get; }

    /// <summary>True for tool-level failures (isError in the MCP result).</summary>
    public bool IsError { get; }

    /// <summary>Successful text result.</summary>
    public static McpToolResult Ok(string text) => new(text, null, false);

    /// <summary>Successful result with structuredContent. <paramref name="structuredJson"/> must be a JSON object.</summary>
    public static McpToolResult Ok(string text, string structuredJson)
    {
        ArgumentNullException.ThrowIfNull(structuredJson);
        using (System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(structuredJson))
        {
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
                throw new ArgumentException("structuredJson must be a JSON object.", nameof(structuredJson));
        }
        return new McpToolResult(text, structuredJson, false);
    }

    /// <summary>Tool failure result (isError = true). The message is shown to the model.</summary>
    public static McpToolResult Error(string message) => new(message, null, true);
}

/// <summary>A registered tool: metadata, input schema, annotations and handler.</summary>
public sealed class McpTool
{
    internal McpTool(string name, string title, string description, McpSchemaNode inputSchema,
        bool readOnly, bool destructive, bool runOnHostThread, McpToolHandler handler)
    {
        Name = name;
        Title = title;
        Description = description;
        InputSchema = inputSchema;
        ReadOnly = readOnly;
        Destructive = destructive;
        RunOnHostThread = runOnHostThread;
        Handler = handler;
    }

    /// <summary>Unique tool name (1-64 chars: letters, digits, '_', '.', '-').</summary>
    public string Name { get; }

    /// <summary>Human-readable title.</summary>
    public string Title { get; }

    /// <summary>Description shown to the model.</summary>
    public string Description { get; }

    /// <summary>JSON Schema for the arguments object.</summary>
    public McpSchemaNode InputSchema { get; }

    /// <summary>annotations.readOnlyHint.</summary>
    public bool ReadOnly { get; }

    /// <summary>annotations.destructiveHint. Declared at registration; there is no default.</summary>
    public bool Destructive { get; }

    /// <summary>When true the handler runs on the host thread via <see cref="McpToolRegistry.PumpHostThread"/>.</summary>
    public bool RunOnHostThread { get; }

    /// <summary>The handler.</summary>
    public McpToolHandler Handler { get; }
}
