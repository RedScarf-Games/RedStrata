using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using RedStrata.Mcp.Protocol;

namespace RedStrata.Mcp.Schema;

/// <summary>
/// One node of a JSON Schema document built with the fluent <see cref="McpSchema"/> factories.
/// Supports object (properties, required), string (maxLength, enum), integer/number (range), boolean and array (items, maxItems).
/// </summary>
public sealed class McpSchemaNode
{
    private readonly List<PropertyEntry> _properties = new();
    private string? _description;
    private string[]? _enumValues;
    private double? _minimum;
    private double? _maximum;
    private int? _maxLength;
    private int? _maxItems;
    private McpSchemaNode? _items;
    private bool? _additionalProperties;

    private readonly record struct PropertyEntry(string Name, McpSchemaNode Node, bool Required);

    internal McpSchemaNode(string type) => Type = type;

    /// <summary>JSON Schema "type" keyword of this node.</summary>
    public string Type { get; }

    /// <summary>Adds a human-readable description.</summary>
    public McpSchemaNode Describe(string? text)
    {
        _description = text;
        return this;
    }

    /// <summary>Numeric bounds (integer and number nodes).</summary>
    public McpSchemaNode Range(double? min, double? max)
    {
        _minimum = min;
        _maximum = max;
        return this;
    }

    /// <summary>Maximum string length (string nodes).</summary>
    public McpSchemaNode MaxLength(int max)
    {
        _maxLength = max;
        return this;
    }

    /// <summary>Maximum item count (array nodes).</summary>
    public McpSchemaNode MaxItems(int max)
    {
        _maxItems = max;
        return this;
    }

    /// <summary>Adds a property to an object node. Names must be unique.</summary>
    public McpSchemaNode Property(string name, McpSchemaNode node, bool required = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(node);
        if (Type != "object") throw new InvalidOperationException("Properties can only be added to object schemas.");
        foreach (PropertyEntry p in _properties)
        {
            if (p.Name == name) throw new ArgumentException($"Duplicate schema property '{name}'.", nameof(name));
        }
        _properties.Add(new PropertyEntry(name, node, required));
        return this;
    }

    /// <summary>Sets additionalProperties on an object node (omitted by default).</summary>
    public McpSchemaNode AdditionalProperties(bool allowed)
    {
        _additionalProperties = allowed;
        return this;
    }

    internal void SetEnum(string[] values) => _enumValues = values;

    internal void SetItems(McpSchemaNode items) => _items = items;

    /// <summary>Writes this node as JSON Schema.</summary>
    public void WriteTo(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteString("type", Type);
        if (_description is not null) w.WriteString("description", _description);
        if (_enumValues is not null)
        {
            w.WriteStartArray("enum");
            foreach (string v in _enumValues) w.WriteStringValue(v);
            w.WriteEndArray();
        }
        if (_minimum is double min) w.WriteNumber("minimum", min);
        if (_maximum is double max) w.WriteNumber("maximum", max);
        if (_maxLength is int maxLength) w.WriteNumber("maxLength", maxLength);
        if (_maxItems is int maxItems) w.WriteNumber("maxItems", maxItems);
        if (_items is not null)
        {
            w.WritePropertyName("items");
            _items.WriteTo(w);
        }
        if (Type == "object")
        {
            w.WriteStartObject("properties");
            bool anyRequired = false;
            foreach (PropertyEntry p in _properties)
            {
                w.WritePropertyName(p.Name);
                p.Node.WriteTo(w);
                anyRequired |= p.Required;
            }
            w.WriteEndObject();
            if (anyRequired)
            {
                w.WriteStartArray("required");
                foreach (PropertyEntry p in _properties)
                {
                    if (p.Required) w.WriteStringValue(p.Name);
                }
                w.WriteEndArray();
            }
            if (_additionalProperties is bool ap) w.WriteBoolean("additionalProperties", ap);
        }
        w.WriteEndObject();
    }

    /// <summary>Serialises this node to UTF-8 JSON bytes.</summary>
    public byte[] ToUtf8Bytes() => Encoding.UTF8.GetBytes(JsonRpc.Build(WriteTo));
}

/// <summary>Factories for the small fluent JSON Schema builder used by tool input schemas.</summary>
public static class McpSchema
{
    /// <summary>Object schema, the root of every tool input schema. Add properties with <see cref="McpSchemaNode.Property"/>.</summary>
    public static McpSchemaNode Object() => new("object");

    /// <summary>String schema.</summary>
    public static McpSchemaNode String() => new("string");

    /// <summary>Integer schema.</summary>
    public static McpSchemaNode Integer() => new("integer");

    /// <summary>Number (floating point) schema.</summary>
    public static McpSchemaNode Number() => new("number");

    /// <summary>Boolean schema.</summary>
    public static McpSchemaNode Boolean() => new("boolean");

    /// <summary>String restricted to a fixed set of values.</summary>
    public static McpSchemaNode OneOf(params string[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Length == 0) throw new ArgumentException("At least one value is required.", nameof(values));
        var node = new McpSchemaNode("string");
        node.SetEnum(values);
        return node;
    }

    /// <summary>Array schema with the given item schema.</summary>
    public static McpSchemaNode ArrayOf(McpSchemaNode items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var node = new McpSchemaNode("array");
        node.SetItems(items);
        return node;
    }
}
