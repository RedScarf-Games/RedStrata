using System;
using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using RedStrata.Core.Mathematics;
using RedStrata.Mcp.Tools;

namespace RedStrata.Server.Mcp;

/// <summary>Small helpers that build tool result JSON with <see cref="Utf8JsonWriter"/>.</summary>
internal static class WorldMcpJson
{
    /// <summary>Builds a JSON object; <paramref name="write"/> writes its properties.</summary>
    internal static string Build(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            write(w);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Wraps a JSON document as a successful tool result.</summary>
    internal static Task<McpToolResult> Reply(string json) => Task.FromResult(McpToolResult.Ok(json, json));

    /// <summary>Writes a named object with x, y and z integer fields.</summary>
    internal static void WriteInt3(Utf8JsonWriter w, string name, Int3 value)
    {
        w.WriteStartObject(name);
        w.WriteNumber("x", value.X);
        w.WriteNumber("y", value.Y);
        w.WriteNumber("z", value.Z);
        w.WriteEndObject();
    }

    /// <summary>Writes a named object with x, y and z number fields.</summary>
    internal static void WriteDouble3(Utf8JsonWriter w, string name, Double3 value)
    {
        w.WriteStartObject(name);
        w.WriteNumber("x", value.X);
        w.WriteNumber("y", value.Y);
        w.WriteNumber("z", value.Z);
        w.WriteEndObject();
    }
}
