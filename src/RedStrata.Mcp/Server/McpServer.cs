using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RedStrata.Core.Diagnostics;
using RedStrata.Mcp.Protocol;
using RedStrata.Mcp.Resources;
using RedStrata.Mcp.Tools;

namespace RedStrata.Mcp.Server;

/// <summary>
/// Transport-independent MCP request handler. Transports feed raw JSON-RPC messages into
/// <see cref="HandleMessageAsync"/> and write back whatever string it returns.
/// </summary>
public sealed class McpServer
{
    private const int ToolPageSize = 50;
    private const int MaxResourceReadChars = McpResourceRegistry.MaxTextLength;

    private readonly Logger _logger;

    /// <summary>Creates a server. Nothing runs until a transport is started.</summary>
    /// <param name="options">Server options. <see cref="McpServerOptions.MaxMessageBytes"/> must be between 1 KiB and 16 MiB.</param>
    /// <param name="logger">Logger for diagnostics. Never writes to stdout.</param>
    public McpServer(McpServerOptions options, Logger logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaxMessageBytes < 1024 || options.MaxMessageBytes > 16 * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxMessageBytes must be between 1 KiB and 16 MiB.");
        Options = options;
        _logger = logger.For("mcp");
        Tools = new McpToolRegistry();
        Resources = new McpResourceRegistry();
        Tools.Changed += OnToolsChanged;
    }

    /// <summary>Server options.</summary>
    public McpServerOptions Options { get; }

    /// <summary>Tools exposed to clients. Register built-ins and host tools here.</summary>
    public McpToolRegistry Tools { get; }

    /// <summary>Text resources exposed to clients.</summary>
    public McpResourceRegistry Resources { get; }

    /// <summary>
    /// Sink for server-initiated notifications (JSON text). Set by stdio transports. Null when no push channel exists.
    /// </summary>
    public Action<string>? Notifications { get; set; }

    /// <summary>Runs queued host-thread tool work for up to <paramref name="budget"/>. Call from the host main loop.</summary>
    /// <returns>Number of work items executed.</returns>
    public int PumpHostThread(TimeSpan budget) => Tools.PumpHostThread(budget);

    /// <summary>
    /// Handles one JSON-RPC message.
    /// </summary>
    /// <returns>The response text, or null when no response must be sent (notifications, client responses).</returns>
    public async Task<string?> HandleMessageAsync(string json, McpSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(session);

        if (json.Length > Options.MaxMessageBytes)
            return JsonRpc.Error(NullId(), McpErrorCodes.InvalidRequest, "Message too large.");

        using JsonDocument? doc = ParseOrNull(json);
        if (doc is null)
            return JsonRpc.Error(NullId(), McpErrorCodes.ParseError, "Parse error.");

        JsonElement root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Array)
            return JsonRpc.Error(NullId(), McpErrorCodes.InvalidRequest, "Batch requests are not supported.");
        if (root.ValueKind != JsonValueKind.Object)
            return JsonRpc.Error(NullId(), McpErrorCodes.InvalidRequest, "Request must be a JSON object.");

        bool hasId = root.TryGetProperty("id", out JsonElement id);
        if (hasId && id.ValueKind != JsonValueKind.String && id.ValueKind != JsonValueKind.Number)
            return JsonRpc.Error(NullId(), McpErrorCodes.InvalidRequest, "Request id must be a string or number.");

        if (!root.TryGetProperty("method", out JsonElement methodEl))
        {
            // A client response to a server request. This server sends no requests, so ignore it.
            if (hasId && (root.TryGetProperty("result", out _) || root.TryGetProperty("error", out _))) return null;
            return Invalid(id, hasId, "Missing method.");
        }

        if (methodEl.ValueKind != JsonValueKind.String || !root.TryGetProperty("jsonrpc", out JsonElement version)
            || version.ValueKind != JsonValueKind.String || version.GetString() != "2.0")
            return Invalid(id, hasId, "Expected jsonrpc 2.0 with a string method.");

        string method = methodEl.GetString()!;
        root.TryGetProperty("params", out JsonElement parameters);
        if (parameters.ValueKind != JsonValueKind.Undefined && parameters.ValueKind != JsonValueKind.Object
            && parameters.ValueKind != JsonValueKind.Null)
            return Invalid(id, hasId, "params must be an object.");

        if (!hasId)
        {
            HandleNotification(method, parameters, session);
            return null;
        }

        try
        {
            if (!session.Initialized && method != "initialize" && method != "ping")
                throw new McpProtocolException(McpErrorCodes.InvalidRequest, "Server not initialized.");

            return await DispatchRequestAsync(method, id, parameters, session, cancellationToken).ConfigureAwait(false);
        }
        catch (McpProtocolException ex)
        {
            return JsonRpc.Error(id, ex.Code, ex.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            _logger.Error("Unhandled error in MCP method " + method, ex);
            return JsonRpc.Error(id, McpErrorCodes.InternalError, "Internal error.");
        }
    }

    private void OnToolsChanged()
    {
        Action<string>? sink = Notifications;
        sink?.Invoke(JsonRpc.Notification("notifications/tools/list_changed", null));
    }

    private void HandleNotification(string method, JsonElement parameters, McpSession session)
    {
        if (method == "notifications/cancelled"
            && parameters.ValueKind == JsonValueKind.Object
            && parameters.TryGetProperty("requestId", out JsonElement requestId)
            && (requestId.ValueKind == JsonValueKind.String || requestId.ValueKind == JsonValueKind.Number))
        {
            session.CancelPending(requestId.GetRawText());
        }
        // notifications/initialized and unknown notifications are ignored.
    }

    private async Task<string?> DispatchRequestAsync(string method, JsonElement id, JsonElement parameters,
        McpSession session, CancellationToken ct)
    {
        switch (method)
        {
            case "initialize":
                return Initialize(id, parameters, session);
            case "ping":
                return JsonRpc.Result(id, w => { w.WriteStartObject(); w.WriteEndObject(); });
            case "tools/list":
                return ListTools(id, parameters);
            case "tools/call":
                return await CallToolAsync(id, parameters, session, ct).ConfigureAwait(false);
            case "resources/list":
                return ListResources(id);
            case "resources/read":
                return await ReadResourceAsync(id, parameters, ct).ConfigureAwait(false);
            case "prompts/list":
                return JsonRpc.Result(id, w =>
                {
                    w.WriteStartObject();
                    w.WriteStartArray("prompts");
                    w.WriteEndArray();
                    w.WriteEndObject();
                });
            default:
                throw new McpProtocolException(McpErrorCodes.MethodNotFound, "Method not found: " + method);
        }
    }

    private string Initialize(JsonElement id, JsonElement parameters, McpSession session)
    {
        string requested = RequireString(parameters, "protocolVersion", 64);
        string negotiated = McpProtocolVersions.IsSupported(requested) ? requested : McpProtocolVersions.Latest;
        session.SetProtocolVersion(negotiated);
        _logger.Info("MCP session initialized with protocol " + negotiated);

        return JsonRpc.Result(id, w =>
        {
            w.WriteStartObject();
            w.WriteString("protocolVersion", negotiated);
            w.WriteStartObject("capabilities");
            w.WriteStartObject("tools");
            w.WriteBoolean("listChanged", true);
            w.WriteEndObject();
            w.WriteStartObject("resources");
            w.WriteBoolean("subscribe", false);
            w.WriteBoolean("listChanged", false);
            w.WriteEndObject();
            w.WriteStartObject("prompts");
            w.WriteBoolean("listChanged", false);
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteStartObject("serverInfo");
            w.WriteString("name", Options.ServerName);
            w.WriteString("version", Options.ServerVersion);
            w.WriteEndObject();
            w.WriteEndObject();
        });
    }

    private string ListTools(JsonElement id, JsonElement parameters)
    {
        int offset = 0;
        if (parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("cursor", out JsonElement cursor))
        {
            if (cursor.ValueKind != JsonValueKind.String
                || !int.TryParse(cursor.GetString(), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out offset)
                || offset < 0)
                throw new McpProtocolException(McpErrorCodes.InvalidParams, "Invalid cursor.");
        }

        McpTool[] all = Tools.Snapshot();
        if (offset > all.Length) offset = all.Length;
        int end = Math.Min(all.Length, offset + ToolPageSize);
        int next = end;

        return JsonRpc.Result(id, w =>
        {
            w.WriteStartObject();
            w.WriteStartArray("tools");
            for (int i = offset; i < end; i++)
            {
                McpTool tool = all[i];
                w.WriteStartObject();
                w.WriteString("name", tool.Name);
                w.WriteString("title", tool.Title);
                w.WriteString("description", tool.Description);
                w.WritePropertyName("inputSchema");
                tool.InputSchema.WriteTo(w);
                w.WriteStartObject("annotations");
                w.WriteBoolean("readOnlyHint", tool.ReadOnly);
                w.WriteBoolean("destructiveHint", tool.Destructive);
                w.WriteEndObject();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            if (next < all.Length) w.WriteString("nextCursor", next.ToString(System.Globalization.CultureInfo.InvariantCulture));
            w.WriteEndObject();
        });
    }

    private async Task<string?> CallToolAsync(JsonElement id, JsonElement parameters, McpSession session, CancellationToken ct)
    {
        string name = RequireString(parameters, "name", 64);
        if (!Tools.TryGet(name, out McpTool? tool) || tool is null)
            throw new McpProtocolException(McpErrorCodes.InvalidParams, "Unknown tool: " + name);

        JsonElement arguments;
        using JsonDocument? emptyArgs = parameters.TryGetProperty("arguments", out arguments) && arguments.ValueKind != JsonValueKind.Null
            ? null
            : JsonDocument.Parse("{}");
        if (emptyArgs is not null) arguments = emptyArgs.RootElement;
        if (arguments.ValueKind != JsonValueKind.Object)
            throw new McpProtocolException(McpErrorCodes.InvalidParams, "arguments must be an object.");

        // Optional progress token from _meta.progressToken. Cloned so it outlives this method's JsonDocument.
        JsonElement progressToken = default;
        bool hasProgress = false;
        if (parameters.TryGetProperty("_meta", out JsonElement meta) && meta.ValueKind == JsonValueKind.Object
            && meta.TryGetProperty("progressToken", out JsonElement token)
            && (token.ValueKind == JsonValueKind.String || token.ValueKind == JsonValueKind.Number))
        {
            progressToken = token.Clone();
            hasProgress = true;
        }

        string key = id.GetRawText();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (!session.TryAddPending(key, cts))
            throw new McpProtocolException(McpErrorCodes.InternalError, "Duplicate or too many pending requests.");

        Action<double, double, string?>? progress = hasProgress
            ? (value, total, message) => SendProgress(progressToken, value, total, message)
            : null;
        var context = new McpToolContext(cts.Token, _logger.For("tool." + name), progress);
        McpArgs args = new(arguments);
        McpToolHandler handler = tool.Handler;
        TimeSpan budget = tool.RunOnHostThread ? Options.HostThreadTimeout : Options.RequestTimeout;

        async Task<McpToolResult> RunAsync()
        {
            try
            {
                return await handler(args, context).ConfigureAwait(false);
            }
            catch (McpArgumentException ex)
            {
                // Invalid arguments are a protocol error (-32602), not a tool execution error.
                throw new McpProtocolException(McpErrorCodes.InvalidParams, ex.Message);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                return McpToolResult.Error("Tool call was cancelled.");
            }
            catch (Exception ex)
            {
                _logger.Error("Tool " + name + " failed.", ex);
                return McpToolResult.Error("Tool failed with an internal error.");
            }
        }

        try
        {
            Task<McpToolResult> work = tool.RunOnHostThread
                ? Tools.EnqueueHostThread(RunAsync, cts.Token)
                : RunAsync();

            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration reg = cts.Token.Register(() => cancelled.TrySetResult());
            Task timeout = Task.Delay(budget, CancellationToken.None);
            Task winner = await Task.WhenAny(work, timeout, cancelled.Task).ConfigureAwait(false);

            if (winner == work)
            {
                McpToolResult result = await work.ConfigureAwait(false);
                return JsonRpc.Result(id, w => WriteToolResult(w, result));
            }

            if (winner == cancelled.Task)
            {
                // Client cancelled, or the transport is shutting down. Per spec, no response is sent.
                return null;
            }

            cts.Cancel();
            _logger.Warn("Tool " + name + " timed out after " + budget.TotalMilliseconds.ToString("0") + " ms.");
            McpToolResult timedOut = McpToolResult.Error("Tool timed out after " + budget.TotalMilliseconds.ToString("0") + " ms.");
            return JsonRpc.Result(id, w => WriteToolResult(w, timedOut));
        }
        finally
        {
            session.RemovePending(key);
        }
    }

    private static void WriteToolResult(Utf8JsonWriter w, McpToolResult result)
    {
        w.WriteStartObject();
        w.WriteStartArray("content");
        w.WriteStartObject();
        w.WriteString("type", "text");
        w.WriteString("text", result.Text);
        w.WriteEndObject();
        w.WriteEndArray();
        if (result.StructuredJson is not null)
        {
            w.WritePropertyName("structuredContent");
            w.WriteRawValue(result.StructuredJson);
        }
        if (result.IsError) w.WriteBoolean("isError", true);
        w.WriteEndObject();
    }

    private void SendProgress(JsonElement token, double value, double total, string? message)
    {
        Action<string>? sink = Notifications;
        if (sink is null) return;
        sink(JsonRpc.Notification("notifications/progress", w =>
        {
            w.WriteStartObject();
            w.WritePropertyName("progressToken");
            token.WriteTo(w);
            w.WriteNumber("progress", value);
            w.WriteNumber("total", total);
            if (message is not null) w.WriteString("message", message);
            w.WriteEndObject();
        }));
    }

    private string ListResources(JsonElement id)
    {
        McpResource[] all = Resources.Snapshot();
        return JsonRpc.Result(id, w =>
        {
            w.WriteStartObject();
            w.WriteStartArray("resources");
            foreach (McpResource r in all)
            {
                w.WriteStartObject();
                w.WriteString("uri", r.Uri);
                w.WriteString("name", r.Name);
                w.WriteString("title", r.Title);
                if (r.Description is not null) w.WriteString("description", r.Description);
                w.WriteString("mimeType", r.MimeType);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        });
    }

    private async Task<string?> ReadResourceAsync(JsonElement id, JsonElement parameters, CancellationToken ct)
    {
        string uri = RequireString(parameters, "uri", 2048);
        if (!Resources.TryGet(uri, out McpResource? resource) || resource is null)
            throw new McpProtocolException(McpErrorCodes.ResourceNotFound, "Resource not found: " + uri);

        string text = await resource.ReadText(ct).ConfigureAwait(false);
        if (text.Length > MaxResourceReadChars)
            throw new McpProtocolException(McpErrorCodes.InternalError, "Resource exceeds the maximum size.");

        return JsonRpc.Result(id, w =>
        {
            w.WriteStartObject();
            w.WriteStartArray("contents");
            w.WriteStartObject();
            w.WriteString("uri", resource.Uri);
            w.WriteString("mimeType", resource.MimeType);
            w.WriteString("text", text);
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
        });
    }

    private static string RequireString(JsonElement parameters, string name, int maxLength)
    {
        if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty(name, out JsonElement v)
            || v.ValueKind != JsonValueKind.String)
            throw new McpProtocolException(McpErrorCodes.InvalidParams, "'" + name + "' must be a string.");
        string? s = v.GetString();
        if (string.IsNullOrEmpty(s) || s.Length > maxLength)
            throw new McpProtocolException(McpErrorCodes.InvalidParams, "'" + name + "' is empty or too long.");
        return s;
    }

    private static string Invalid(JsonElement id, bool hasId, string message)
    {
        return hasId ? JsonRpc.Error(id, McpErrorCodes.InvalidRequest, message)
            : JsonRpc.Error(NullId(), McpErrorCodes.InvalidRequest, message);
    }

    private static JsonDocument? ParseOrNull(string json)
    {
        try
        {
            return JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement NullId()
    {
        using JsonDocument doc = JsonDocument.Parse("null");
        return doc.RootElement.Clone();
    }
}
