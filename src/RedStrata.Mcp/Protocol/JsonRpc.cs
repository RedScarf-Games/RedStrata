using System;
using System.Buffers;
using System.Text;
using System.Text.Json;

namespace RedStrata.Mcp.Protocol;

/// <summary>JSON-RPC 2.0 error codes used by the MCP server.</summary>
public static class McpErrorCodes
{
    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;

    /// <summary>MCP-specific code for a resource that does not exist.</summary>
    public const int ResourceNotFound = -32002;
}

/// <summary>Protocol revisions the server can speak. The latest is offered when a client asks for an unknown one.</summary>
public static class McpProtocolVersions
{
    public const string Latest = "2025-06-18";

    public static readonly string[] Supported = ["2025-06-18", "2025-03-26", "2024-11-05"];

    public static bool IsSupported(string version) => Array.IndexOf(Supported, version) >= 0;
}

/// <summary>Thrown inside request handling to produce a JSON-RPC protocol error (not a tool error result).</summary>
public sealed class McpProtocolException(int code, string message) : Exception(message)
{
    /// <summary>JSON-RPC error code.</summary>
    public int Code { get; } = code;
}

/// <summary>Builds compact JSON-RPC 2.0 messages as UTF-8 text.</summary>
public static class JsonRpc
{
    /// <summary>Runs <paramref name="write"/> against a compact writer and returns the produced JSON text.</summary>
    public static string Build(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            write(writer);
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Success response. <paramref name="id"/> is the request id (Undefined is written as null).</summary>
    public static string Result(JsonElement id, Action<Utf8JsonWriter> writeResult) => Build(w =>
    {
        w.WriteStartObject();
        w.WriteString("jsonrpc", "2.0");
        w.WritePropertyName("id");
        WriteId(w, id);
        w.WritePropertyName("result");
        writeResult(w);
        w.WriteEndObject();
    });

    /// <summary>Error response. Use <c>default</c> for the id when the request id is unknown.</summary>
    public static string Error(JsonElement id, int code, string message) => Build(w =>
    {
        w.WriteStartObject();
        w.WriteString("jsonrpc", "2.0");
        w.WritePropertyName("id");
        WriteId(w, id);
        w.WriteStartObject("error");
        w.WriteNumber("code", code);
        w.WriteString("message", message);
        w.WriteEndObject();
        w.WriteEndObject();
    });

    /// <summary>Notification (no id, no response expected).</summary>
    public static string Notification(string method, Action<Utf8JsonWriter>? writeParams)
    {
        return Build(w =>
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WriteString("method", method);
            if (writeParams is not null)
            {
                w.WritePropertyName("params");
                writeParams(w);
            }
            w.WriteEndObject();
        });
    }

    internal static void WriteId(Utf8JsonWriter w, JsonElement id)
    {
        if (id.ValueKind == JsonValueKind.Undefined) w.WriteNullValue();
        else id.WriteTo(w);
    }
}
