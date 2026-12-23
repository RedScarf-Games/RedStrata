using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RedStrata.Mcp.Schema;

namespace RedStrata.Mcp.Tools;

/// <summary>Registry of tools exposed through tools/list and tools/call. Thread-safe.</summary>
public sealed class McpToolRegistry
{
    /// <summary>Maximum number of registered tools.</summary>
    public const int MaxTools = 256;

    private readonly object _gate = new();
    private readonly SortedDictionary<string, McpTool> _tools = new(StringComparer.Ordinal);
    private readonly HostThreadQueue _hostThread = new();

    /// <summary>Raised after a tool is added or removed. The server turns it into notifications/tools/list_changed.</summary>
    public event Action? Changed;

    /// <summary>Number of registered tools.</summary>
    public int Count
    {
        get { lock (_gate) return _tools.Count; }
    }

    /// <summary>
    /// Registers a tool. <paramref name="readOnly"/> and <paramref name="destructive"/> are required so every tool declares its hints.
    /// </summary>
    public void Register(string name, string title, string description, McpSchemaNode inputSchema,
        bool readOnly, bool destructive, McpToolHandler handler, bool runOnHostThread = false)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(inputSchema);
        ArgumentNullException.ThrowIfNull(handler);
        if (!IsValidName(name)) throw new ArgumentException("Tool names are 1-64 characters: letters, digits, '_', '.', '-'.", nameof(name));
        if (inputSchema.Type != "object") throw new ArgumentException("Tool input schemas must be object schemas.", nameof(inputSchema));
        var tool = new McpTool(name, title, description, inputSchema, readOnly, destructive, runOnHostThread, handler);
        lock (_gate)
        {
            if (_tools.ContainsKey(name)) throw new InvalidOperationException($"Tool '{name}' is already registered.");
            if (_tools.Count >= MaxTools) throw new InvalidOperationException($"At most {MaxTools} tools can be registered.");
            _tools.Add(name, tool);
        }
        Changed?.Invoke();
    }

    /// <summary>Removes a tool. Returns false when it was not registered.</summary>
    public bool Remove(string name)
    {
        bool removed;
        lock (_gate) removed = _tools.Remove(name);
        if (removed) Changed?.Invoke();
        return removed;
    }

    /// <summary>Runs queued host-thread tool calls for up to <paramref name="budget"/>. Call from the engine's main thread.</summary>
    /// <returns>Number of calls started.</returns>
    public int PumpHostThread(TimeSpan budget) => _hostThread.Pump(budget);

    internal bool TryGet(string name, out McpTool? tool)
    {
        lock (_gate) return _tools.TryGetValue(name, out tool);
    }

    internal McpTool[] Snapshot()
    {
        lock (_gate)
        {
            var list = new McpTool[_tools.Count];
            _tools.Values.CopyTo(list, 0);
            return list;
        }
    }

    internal Task<McpToolResult> EnqueueHostThread(Func<Task<McpToolResult>> run, CancellationToken cancel) =>
        _hostThread.Enqueue(run, cancel);

    private static bool IsValidName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 64) return false;
        foreach (char c in name)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-';
            if (!ok) return false;
        }
        return true;
    }
}
