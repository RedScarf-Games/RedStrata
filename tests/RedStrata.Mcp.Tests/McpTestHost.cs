using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RedStrata.Core.Diagnostics;
using RedStrata.Testing;
using RedStrata.Mcp.Schema;
using RedStrata.Mcp.Server;
using RedStrata.Mcp.Tools;

namespace RedStrata.Mcp.Tests;

/// <summary>Shared helpers for building servers and inspecting JSON-RPC responses.</summary>
internal static class McpTestHost
{
    public static McpServer CreateServer(Action<McpServerOptions>? configure = null)
    {
        var options = new McpServerOptions { Enabled = true };
        configure?.Invoke(options);
        return new McpServer(options, new Logger(new RingLogSink(64), "mcp.test"));
    }

    public static McpSession NewSession() => McpSession.Create();

    /// <summary>Creates a session and performs the initialize handshake so later requests are accepted.</summary>
    public static async Task<McpSession> InitializeAsync(McpServer server)
    {
        var session = McpSession.Create();
        await server.HandleMessageAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}",
            session, CancellationToken.None);
        return session;
    }

    public static void RegisterEcho(McpServer server)
    {
        server.Tools.Register(
            "echo", "Echo", "Echoes the text argument.",
            McpSchema.Object().Property("text", McpSchema.String(), required: true),
            readOnly: true, destructive: false,
            handler: (args, ctx) => Task.FromResult(McpToolResult.Ok(args.RequireString("text"))));
    }

    public static JsonDocument Parse(string? json)
    {
        Assert.NotNull(json, "Expected a response");
        return JsonDocument.Parse(json!);
    }
}
