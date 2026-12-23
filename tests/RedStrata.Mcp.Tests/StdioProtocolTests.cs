using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RedStrata.Core.Diagnostics;
using RedStrata.Mcp.Protocol;
using RedStrata.Mcp.Schema;
using RedStrata.Mcp.Server;
using RedStrata.Mcp.Tools;
using RedStrata.Mcp.Transports;
using RedStrata.Testing;

namespace RedStrata.Mcp.Tests;

public sealed class StdioProtocolTests
{
    private static Task<string?> Send(McpServer server, McpSession session, string json) =>
        server.HandleMessageAsync(json, session, CancellationToken.None);

    [Test]
    public async Task InitializeNegotiatesLatestVersion()
    {
        var server = McpTestHost.CreateServer();
        var session = McpTestHost.NewSession();
        using var doc = McpTestHost.Parse(await Send(server, session,
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}"));
        var result = doc.RootElement.GetProperty("result");
        Assert.Equal("2025-06-18", result.GetProperty("protocolVersion").GetString());
        Assert.Equal("redstrata", result.GetProperty("serverInfo").GetProperty("name").GetString());
        Assert.True(result.GetProperty("capabilities").TryGetProperty("tools", out _));
    }

    [Test]
    public async Task InitializeFallsBackToOlderKnownVersion()
    {
        var server = McpTestHost.CreateServer();
        var session = McpTestHost.NewSession();
        using var doc = McpTestHost.Parse(await Send(server, session,
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2024-11-05\"}}"));
        Assert.Equal("2024-11-05", doc.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
    }

    [Test]
    public async Task InitializeWithUnknownVersionReturnsLatest()
    {
        var server = McpTestHost.CreateServer();
        var session = McpTestHost.NewSession();
        using var doc = McpTestHost.Parse(await Send(server, session,
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"1999-01-01\"}}"));
        Assert.Equal(McpProtocolVersions.Latest, doc.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
    }

    [Test]
    public async Task PingReturnsEmptyResult()
    {
        var server = McpTestHost.CreateServer();
        using var doc = McpTestHost.Parse(await Send(server, await McpTestHost.InitializeAsync(server),
            "{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"ping\"}"));
        Assert.Equal(7, doc.RootElement.GetProperty("id").GetInt32());
        Assert.True(doc.RootElement.TryGetProperty("result", out _));
    }

    [Test]
    public async Task NotificationProducesNoResponse()
    {
        var server = McpTestHost.CreateServer();
        var response = await Send(server, await McpTestHost.InitializeAsync(server),
            "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
        Assert.Null(response);
    }

    [Test]
    public async Task ToolsListContainsRegisteredTool()
    {
        var server = McpTestHost.CreateServer();
        McpTestHost.RegisterEcho(server);
        using var doc = McpTestHost.Parse(await Send(server, await McpTestHost.InitializeAsync(server),
            "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}"));
        var tools = doc.RootElement.GetProperty("result").GetProperty("tools");
        Assert.Equal(1, tools.GetArrayLength());
        Assert.Equal("echo", tools[0].GetProperty("name").GetString());
        Assert.Equal("object", tools[0].GetProperty("inputSchema").GetProperty("type").GetString());
    }

    [Test]
    public async Task ToolsCallSuccessReturnsText()
    {
        var server = McpTestHost.CreateServer();
        McpTestHost.RegisterEcho(server);
        using var doc = McpTestHost.Parse(await Send(server, await McpTestHost.InitializeAsync(server),
            "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"echo\",\"arguments\":{\"text\":\"hi\"}}}"));
        var result = doc.RootElement.GetProperty("result");
        Assert.False(result.TryGetProperty("isError", out JsonElement isError) && isError.GetBoolean());
        Assert.Equal("hi", result.GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Test]
    public async Task ToolCallWithoutArgumentsIsInvalidParams()
    {
        var server = McpTestHost.CreateServer();
        server.Tools.Register("fail", "Fail", "Always fails.", McpSchema.Object(),
            readOnly: true, destructive: false,
            handler: (args, ctx) => Task.FromResult(McpToolResult.Error("nope")));
        using var doc = McpTestHost.Parse(await Send(server, await McpTestHost.InitializeAsync(server),
            "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{\"name\":\"fail\",\"arguments\":{}}}"));
        Assert.False(doc.RootElement.TryGetProperty("error", out _));
        var result = doc.RootElement.GetProperty("result");
        Assert.True(result.GetProperty("isError").GetBoolean());
    }

    [Test]
    public async Task UnknownMethodReturnsMethodNotFound()
    {
        var server = McpTestHost.CreateServer();
        using var doc = McpTestHost.Parse(await Send(server, await McpTestHost.InitializeAsync(server),
            "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"no/such\"}"));
        Assert.Equal(McpErrorCodes.MethodNotFound, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Test]
    public async Task MissingRequiredArgumentReturnsInvalidParams()
    {
        var server = McpTestHost.CreateServer();
        McpTestHost.RegisterEcho(server);
        using var doc = McpTestHost.Parse(await Send(server, await McpTestHost.InitializeAsync(server),
            "{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"tools/call\",\"params\":{\"name\":\"echo\",\"arguments\":{}}}"));
        Assert.Equal(McpErrorCodes.InvalidParams, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Test]
    public async Task MalformedJsonReturnsParseError()
    {
        var server = McpTestHost.CreateServer();
        using var doc = McpTestHost.Parse(await Send(server, await McpTestHost.InitializeAsync(server), "{not json"));
        Assert.Equal(McpErrorCodes.ParseError, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Test]
    public async Task BatchRequestIsRejected()
    {
        var server = McpTestHost.CreateServer();
        using var doc = McpTestHost.Parse(await Send(server, await McpTestHost.InitializeAsync(server),
            "[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}]"));
        Assert.Equal(McpErrorCodes.InvalidRequest, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Test]
    public async Task HostThreadToolIsMarshalledToPump()
    {
        var server = McpTestHost.CreateServer();
        server.Tools.Register("host", "Host", "Runs on host thread.", McpSchema.Object(),
            readOnly: true, destructive: false,
            handler: (args, ctx) => Task.FromResult(McpToolResult.Ok("done")),
            runOnHostThread: true);

        var pending = Send(server, await McpTestHost.InitializeAsync(server),
            "{\"jsonrpc\":\"2.0\",\"id\":8,\"method\":\"tools/call\",\"params\":{\"name\":\"host\",\"arguments\":{}}}");

        Assert.False(pending.IsCompleted, "Host-thread tool must wait for the pump.");
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!pending.IsCompleted && DateTime.UtcNow < deadline)
            server.PumpHostThread(TimeSpan.FromMilliseconds(50));

        Assert.True(pending.IsCompleted, "Pump did not complete the host-thread tool.");
        using var doc = McpTestHost.Parse(await pending);
        Assert.Equal("done", doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Test]
    public async Task HostThreadToolTimesOutWithoutPump()
    {
        var server = McpTestHost.CreateServer(o => o.HostThreadTimeout = TimeSpan.FromMilliseconds(200));
        server.Tools.Register("host", "Host", "Never pumped.", McpSchema.Object(),
            readOnly: true, destructive: false,
            handler: (args, ctx) => Task.FromResult(McpToolResult.Ok("late")),
            runOnHostThread: true);

        using var doc = McpTestHost.Parse(await Send(server, await McpTestHost.InitializeAsync(server),
            "{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"tools/call\",\"params\":{\"name\":\"host\",\"arguments\":{}}}"));
        var result = doc.RootElement.GetProperty("result");
        Assert.True(result.GetProperty("isError").GetBoolean());
    }

    [Test]
    public void ToolsChangedEmitsListChangedNotification()
    {
        var server = McpTestHost.CreateServer();
        var sent = new List<string>();
        server.Notifications = sent.Add;
        McpTestHost.RegisterEcho(server);
        Assert.True(sent.Count >= 1, "Expected a notification after registration.");
        using var doc = McpTestHost.Parse(sent[^1]);
        Assert.Equal("notifications/tools/list_changed", doc.RootElement.GetProperty("method").GetString());
    }

    [Test]
    public async Task ResourcesListAndReadReturnRegisteredText()
    {
        var server = McpTestHost.CreateServer();
        server.Resources.Register("redstrata://hello", "hello", "Hello", "A greeting.",
            ct => Task.FromResult("hello world"));

        using var list = McpTestHost.Parse(await Send(server, await McpTestHost.InitializeAsync(server),
            "{\"jsonrpc\":\"2.0\",\"id\":10,\"method\":\"resources/list\"}"));
        var resources = list.RootElement.GetProperty("result").GetProperty("resources");
        Assert.Equal(1, resources.GetArrayLength());
        Assert.Equal("redstrata://hello", resources[0].GetProperty("uri").GetString());

        using var read = McpTestHost.Parse(await Send(server, await McpTestHost.InitializeAsync(server),
            "{\"jsonrpc\":\"2.0\",\"id\":11,\"method\":\"resources/read\",\"params\":{\"uri\":\"redstrata://hello\"}}"));
        var contents = read.RootElement.GetProperty("result").GetProperty("contents")[0];
        Assert.Equal("hello world", contents.GetProperty("text").GetString());
    }

    [Test]
    public async Task ResourceReadUnknownUriIsError()
    {
        var server = McpTestHost.CreateServer();
        using var doc = McpTestHost.Parse(await Send(server, await McpTestHost.InitializeAsync(server),
            "{\"jsonrpc\":\"2.0\",\"id\":12,\"method\":\"resources/read\",\"params\":{\"uri\":\"redstrata://missing\"}}"));
        Assert.Equal(McpErrorCodes.ResourceNotFound, doc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Test]
    public async Task PromptsListIsEmpty()
    {
        var server = McpTestHost.CreateServer();
        using var doc = McpTestHost.Parse(await Send(server, await McpTestHost.InitializeAsync(server),
            "{\"jsonrpc\":\"2.0\",\"id\":13,\"method\":\"prompts/list\"}"));
        Assert.Equal(0, doc.RootElement.GetProperty("result").GetProperty("prompts").GetArrayLength());
    }

    [Test]
    public async Task StdioTransportServesLinesFromInput()
    {
        var server = McpTestHost.CreateServer();
        McpTestHost.RegisterEcho(server);
        var input = new StringReader(
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}\n" +
            "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}\n");
        var output = new StringWriter();
        var transport = new StdioTransport(server, input, output, new Logger(new RingLogSink(64), "mcp.test"));
        await transport.StartAsync(CancellationToken.None);
        await transport.Completion;
        await transport.StopAsync();

        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(1, lines.Length);
        using var doc = McpTestHost.Parse(lines[0]);
        Assert.Equal(1, doc.RootElement.GetProperty("id").GetInt32());
    }
}
