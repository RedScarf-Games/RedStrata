using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace RedStrata.Mcp.Resources;

/// <summary>A host-registered text resource.</summary>
public sealed class McpResource
{
    internal McpResource(string uri, string name, string title, string? description, string mimeType,
        Func<CancellationToken, Task<string>> readText)
    {
        Uri = uri;
        Name = name;
        Title = title;
        Description = description;
        MimeType = mimeType;
        ReadText = readText;
    }

    /// <summary>Resource URI.</summary>
    public string Uri { get; }

    /// <summary>Machine name.</summary>
    public string Name { get; }

    /// <summary>Human-readable title.</summary>
    public string Title { get; }

    /// <summary>Optional description.</summary>
    public string? Description { get; }

    /// <summary>MIME type of the text.</summary>
    public string MimeType { get; }

    /// <summary>Produces the current text of the resource.</summary>
    public Func<CancellationToken, Task<string>> ReadText { get; }
}

/// <summary>Registry of text resources served by resources/list and resources/read. Thread-safe.</summary>
public sealed class McpResourceRegistry
{
    /// <summary>Maximum number of registered resources.</summary>
    public const int MaxResources = 256;

    /// <summary>Maximum text size returned by one read, in characters.</summary>
    public const int MaxTextLength = 1 << 20;

    private readonly object _gate = new();
    private readonly SortedDictionary<string, McpResource> _resources = new(StringComparer.Ordinal);

    /// <summary>Registers a text resource. The URI must be absolute (contain a scheme).</summary>
    public void Register(string uri, string name, string title, string? description, Func<CancellationToken, Task<string>> readText, string mimeType = "text/plain")
    {
        ArgumentException.ThrowIfNullOrEmpty(uri);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(readText);
        if (uri.Length > 2048 || uri.IndexOf(':') <= 0) throw new ArgumentException("Resource URIs must be absolute and at most 2048 characters.", nameof(uri));
        var resource = new McpResource(uri, name, title, description, mimeType, readText);
        lock (_gate)
        {
            if (_resources.ContainsKey(uri)) throw new InvalidOperationException($"Resource '{uri}' is already registered.");
            if (_resources.Count >= MaxResources) throw new InvalidOperationException($"At most {MaxResources} resources can be registered.");
            _resources.Add(uri, resource);
        }
    }

    /// <summary>Number of registered resources.</summary>
    public int Count
    {
        get { lock (_gate) return _resources.Count; }
    }

    internal bool TryGet(string uri, out McpResource? resource)
    {
        lock (_gate) return _resources.TryGetValue(uri, out resource);
    }

    internal McpResource[] Snapshot()
    {
        lock (_gate)
        {
            var list = new McpResource[_resources.Count];
            _resources.Values.CopyTo(list, 0);
            return list;
        }
    }
}
