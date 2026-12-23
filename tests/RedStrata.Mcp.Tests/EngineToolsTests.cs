using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RedStrata.Core.Diagnostics;
using RedStrata.Mcp.BuiltIn;
using RedStrata.Mcp.Schema;
using RedStrata.Mcp.Server;
using RedStrata.Mcp.Tools;
using RedStrata.Testing;

namespace RedStrata.Mcp.Tests;

/// <summary>Drives the built-in engine tools through the real JSON-RPC entry point.</summary>
public sealed class EngineToolsTests
{
    private static readonly string[] ExpectedTools = { "engine.info", "engine.metrics", "logs.tail", "engine.gc" };

    private static Task<string?> Send(McpServer server, McpSession session, string json) =>
        server.HandleMessageAsync(json, session, CancellationToken.None);

    private static McpServer CreateEngineServer(MetricsRegistry metrics, RingLogSink logs, IReadOnlyList<string>? modules = null)
    {
        var server = McpTestHost.CreateServer();
        EngineTools.Register(server.Tools, metrics, logs, modules);
        return server;
    }

    private static string CallBody(int id, string name, string argumentsJson) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) +
        ",\"method\":\"tools/call\",\"params\":{\"name\":\"" + name + "\",\"arguments\":" + argumentsJson + "}}";

    /// <summary>Returns the text of the first content item of a successful tool result, parsed as JSON.</summary>
    private static JsonDocument ToolJson(string? response)
    {
        using var outer = McpTestHost.Parse(response);
        var result = outer.RootElement.GetProperty("result");
        Assert.False(result.TryGetProperty("isError", out var isError) && isError.GetBoolean(), "Tool returned isError");
        string text = result.GetProperty("content")[0].GetProperty("text").GetString()!;
        return JsonDocument.Parse(text);
    }

    [Test]
    public async Task EngineToolsListIncludesAllToolsWithSchemaAndAnnotations()
    {
        var server = CreateEngineServer(new MetricsRegistry(), new RingLogSink(16));
        var session = await McpTestHost.InitializeAsync(server);

        using var doc = McpTestHost.Parse(await Send(server, session,
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}"));
        var tools = doc.RootElement.GetProperty("result").GetProperty("tools");

        foreach (string expected in ExpectedTools)
        {
            JsonElement found = default;
            bool present = false;
            foreach (var tool in tools.EnumerateArray())
            {
                if (tool.GetProperty("name").GetString() == expected)
                {
                    found = tool;
                    present = true;
                }
            }
            Assert.True(present, "Missing tool " + expected);
            Assert.Equal("object", found.GetProperty("inputSchema").GetProperty("type").GetString());
            var annotations = found.GetProperty("annotations");
            Assert.True(annotations.GetProperty("readOnlyHint").GetBoolean(), "readOnlyHint for " + expected);
            Assert.False(annotations.GetProperty("destructiveHint").GetBoolean(), "destructiveHint for " + expected);
        }
    }

    [Test]
    public async Task EngineToolsInfoReportsRegisteredModules()
    {
        var server = CreateEngineServer(new MetricsRegistry(), new RingLogSink(16), new[] { "Core", "Mcp" });
        var session = await McpTestHost.InitializeAsync(server);

        using var info = ToolJson(await Send(server, session, CallBody(2, "engine.info", "{}")));
        var root = info.RootElement;
        Assert.Equal(Environment.ProcessId, root.GetProperty("processId").GetInt32());
        var modules = root.GetProperty("modules");
        Assert.Equal(2, modules.GetArrayLength());
        Assert.Equal("Core", modules[0].GetString());
        Assert.Equal("Mcp", modules[1].GetString());
    }

    [Test]
    public async Task EngineToolsMetricsReflectsCounterValueAndFilter()
    {
        var metrics = new MetricsRegistry();
        metrics.Counter("test.engine.counter").Add(5);
        metrics.Counter("other.counter").Add(9);
        var server = CreateEngineServer(metrics, new RingLogSink(16));
        var session = await McpTestHost.InitializeAsync(server);

        using var result = ToolJson(await Send(server, session,
            CallBody(3, "engine.metrics", "{\"filter\":\"TEST.ENGINE\"}")));
        var root = result.RootElement;
        Assert.Equal(1, root.GetProperty("count").GetInt32());
        var item = root.GetProperty("metrics")[0];
        Assert.Equal("test.engine.counter", item.GetProperty("name").GetString());
        Assert.Equal("5", item.GetProperty("value").GetString());

        using var all = ToolJson(await Send(server, session, CallBody(4, "engine.metrics", "{}")));
        Assert.True(all.RootElement.GetProperty("count").GetInt32() >= 2, "Unfiltered call should list both metrics");
    }

    [Test]
    public async Task EngineToolsLogsTailFiltersByLevelCategoryAndCount()
    {
        var logs = new RingLogSink(64);
        logs.Write(LogLevel.Trace, "net.udp", "trace-line", null);
        logs.Write(LogLevel.Info, "net.udp", "info-line", null);
        logs.Write(LogLevel.Warning, "world.gen", "warning-line", null);
        logs.Write(LogLevel.Error, "net.tcp", "error-line", null);
        var server = CreateEngineServer(new MetricsRegistry(), logs);
        var session = await McpTestHost.InitializeAsync(server);

        using var byLevel = ToolJson(await Send(server, session,
            CallBody(5, "logs.tail", "{\"minLevel\":\"warning\"}")));
        Assert.Equal(2, byLevel.RootElement.GetProperty("count").GetInt32());
        Assert.True(byLevel.RootElement.GetProperty("lines")[0].GetString()!.Contains("warning-line"), "Warning line expected");
        Assert.True(byLevel.RootElement.GetProperty("lines")[1].GetString()!.Contains("error-line"), "Error line expected");

        using var byCategory = ToolJson(await Send(server, session,
            CallBody(6, "logs.tail", "{\"category\":\"net\"}")));
        Assert.Equal(3, byCategory.RootElement.GetProperty("count").GetInt32());

        using var limited = ToolJson(await Send(server, session,
            CallBody(7, "logs.tail", "{\"count\":2,\"category\":\"net\",\"minLevel\":\"info\"}")));
        var lines = limited.RootElement.GetProperty("lines");
        Assert.Equal(2, lines.GetArrayLength());
        Assert.True(lines[0].GetString()!.Contains("info-line"), "Oldest kept line should be the info line");
        Assert.True(lines[1].GetString()!.Contains("error-line"), "Newest line should be the error line");
    }

    [Test]
    public async Task EngineToolsInvalidArgumentsReturnErrors()
    {
        var server = CreateEngineServer(new MetricsRegistry(), new RingLogSink(16));
        var session = await McpTestHost.InitializeAsync(server);

        using var zeroCount = McpTestHost.Parse(await Send(server, session,
            CallBody(8, "logs.tail", "{\"count\":0}")));
        Assert.True(zeroCount.RootElement.TryGetProperty("error", out _), "count 0 should be a JSON-RPC error");

        using var badLevel = McpTestHost.Parse(await Send(server, session,
            CallBody(9, "logs.tail", "{\"minLevel\":\"loud\"}")));
        Assert.True(badLevel.RootElement.TryGetProperty("error", out _), "Unknown minLevel should be a JSON-RPC error");

        using var badFilter = McpTestHost.Parse(await Send(server, session,
            CallBody(10, "engine.metrics", "{\"filter\":5}")));
        Assert.True(badFilter.RootElement.TryGetProperty("error", out _), "Non-string filter should be a JSON-RPC error");
    }

    [Test]
    public async Task EngineToolsGcReportsCollectionCounters()
    {
        var server = CreateEngineServer(new MetricsRegistry(), new RingLogSink(16));
        var session = await McpTestHost.InitializeAsync(server);

        using var gc = ToolJson(await Send(server, session, CallBody(11, "engine.gc", "{}")));
        var root = gc.RootElement;
        Assert.True(root.GetProperty("gen0Collections").GetInt64() >= 0, "gen0Collections present");
        Assert.True(root.GetProperty("managedHeapBytes").GetInt64() >= 0, "managedHeapBytes present");
        Assert.True(root.TryGetProperty("latencyMode", out _), "latencyMode present");
    }

    [Test]
    public async Task EngineToolsResourcesListAndReadRoundTrip()
    {
        var server = CreateEngineServer(new MetricsRegistry(), new RingLogSink(16));
        server.Resources.Register("redstrata://test/engine", "engine-test", "Engine test", null,
            ct => Task.FromResult("hello engine"));
        var session = await McpTestHost.InitializeAsync(server);

        using var list = McpTestHost.Parse(await Send(server, session,
            "{\"jsonrpc\":\"2.0\",\"id\":12,\"method\":\"resources/list\"}"));
        var resources = list.RootElement.GetProperty("result").GetProperty("resources");
        Assert.Equal(1, resources.GetArrayLength());
        Assert.Equal("redstrata://test/engine", resources[0].GetProperty("uri").GetString());

        using var read = McpTestHost.Parse(await Send(server, session,
            "{\"jsonrpc\":\"2.0\",\"id\":13,\"method\":\"resources/read\",\"params\":{\"uri\":\"redstrata://test/engine\"}}"));
        var contents = read.RootElement.GetProperty("result").GetProperty("contents");
        Assert.Equal("hello engine", contents[0].GetProperty("text").GetString());
    }

    [Test]
    public async Task EngineToolsHostThreadToolCompletesOnlyAfterPump()
    {
        var server = McpTestHost.CreateServer();
        EngineTools.Register(server.Tools, new MetricsRegistry(), new RingLogSink(16));
        server.Tools.Register(
            "engine.hostcheck", "Host check", "Runs on the host thread.",
            McpSchema.Object().AdditionalProperties(false),
            readOnly: true, destructive: false,
            handler: (args, ctx) => Task.FromResult(McpToolResult.Ok("ran")),
            runOnHostThread: true);
        var session = await McpTestHost.InitializeAsync(server);

        var pending = Send(server, session, CallBody(14, "engine.hostcheck", "{}"));
        await Task.Delay(50);
        Assert.False(pending.IsCompleted, "Host-thread tool must not complete before a pump");

        server.PumpHostThread(TimeSpan.FromSeconds(2));
        string? response = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        using var doc = McpTestHost.Parse(response);
        Assert.Equal("ran", doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
    }
}
