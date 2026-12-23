using System;
using System.Text.Json;
using RedStrata.Entities;
using RedStrata.Mcp.Server;
using RedStrata.Testing;
using RedStrata.Core.Mathematics;
using RedStrata.World.Voxels;

namespace RedStrata.Server.Tests;

/// <summary>World, entity, simulation and resource tools exercised through a real MCP server.</summary>
public sealed class McpWorldToolsTests
{
    private static (McpWorldToolHost host, McpServer server, McpSession session) Setup()
    {
        var host = new McpWorldToolHost();
        var server = McpWorldRpc.CreateServer(host);
        var session = McpWorldRpc.Initialize(server);
        return (host, server, session);
    }

    [Test]
    public void McpWorldToolsListHasAnnotations()
    {
        var (_, server, session) = Setup();
        using var doc = McpWorldRpc.Call(server, session, "tools/list", "{}");
        JsonElement tools = doc.RootElement.GetProperty("result").GetProperty("tools");
        bool sawCell = false, sawEdit = false, sawControl = false;
        foreach (JsonElement tool in tools.EnumerateArray())
        {
            string name = tool.GetProperty("name").GetString()!;
            JsonElement ann = tool.GetProperty("annotations");
            if (name == "world.cell")
            {
                sawCell = true;
                Assert.True(ann.GetProperty("readOnlyHint").GetBoolean(), "world.cell must be read-only");
            }
            else if (name == "world.edit")
            {
                sawEdit = true;
                Assert.False(ann.GetProperty("readOnlyHint").GetBoolean(), "world.edit must not be read-only");
                Assert.True(ann.GetProperty("destructiveHint").GetBoolean(), "world.edit must be destructive");
            }
            else if (name == "sim.control")
            {
                sawControl = true;
                Assert.True(ann.GetProperty("destructiveHint").GetBoolean(), "sim.control must be destructive");
            }
        }
        Assert.True(sawCell && sawEdit && sawControl, "expected world.cell, world.edit and sim.control");
    }

    [Test]
    public void McpWorldCellReportsMaterial()
    {
        var (host, server, session) = Setup();
        using var doc = McpWorldRpc.CallTool(server, session, "world.cell", "{\"x\":0,\"y\":2,\"z\":0}");
        Assert.False(McpWorldRpc.IsToolError(doc), McpWorldRpc.ToolText(doc));
        Assert.True(McpWorldRpc.ToolText(doc).Contains("test:stone"), "stone expected below surface");

        using var air = McpWorldRpc.CallTool(server, session, "world.cell", "{\"x\":0,\"y\":20,\"z\":0}");
        Assert.True(McpWorldRpc.ToolText(air).Contains("air"), "air expected above surface");
    }

    [Test]
    public void McpWorldColumnAndRaycastReturnData()
    {
        var (host, server, session) = Setup();
        using var col = McpWorldRpc.CallTool(server, session, "world.column", "{\"x\":0,\"z\":0}");
        Assert.False(McpWorldRpc.IsToolError(col), McpWorldRpc.ToolText(col));
        Assert.True(McpWorldRpc.ToolText(col).Contains("test:stone"), "column should contain stone");
        Assert.False(McpWorldRpc.ToolText(col).Contains("fill"), "only a partly filled cell has a fill");

        host.Voxels.SetSurface(1, 0, new Fixed(9 * 256 + 100), host.Sand);
        using var partly = McpWorldRpc.CallTool(server, session, "world.column", "{\"x\":1,\"z\":0}");
        Assert.True(McpWorldRpc.ToolText(partly).Contains("\"fill\":100"), McpWorldRpc.ToolText(partly));

        using var ray = McpWorldRpc.CallTool(server, session, "world.raycast",
            "{\"origin\":[0.5,20.5,0.5],\"direction\":[0,-1,0],\"maxDistance\":64,\"mask\":\"solid\"}");
        Assert.False(McpWorldRpc.IsToolError(ray), McpWorldRpc.ToolText(ray));
        string text = McpWorldRpc.ToolText(ray);
        Assert.True(text.Contains("\"hit\":true"), "downward ray must hit the surface");
        Assert.True(text.Contains("test:stone"), "ray must report stone");
    }

    [Test]
    public void McpWorldEditSetsCellAndRejectsInvalidBoxes()
    {
        var (host, server, session) = Setup();
        using var set = McpWorldRpc.CallTool(server, session, "world.edit",
            "{\"op\":\"set\",\"x1\":3,\"y1\":20,\"z1\":3,\"x2\":3,\"y2\":20,\"z2\":3,\"material\":\"test:dirt\"}");
        Assert.False(McpWorldRpc.IsToolError(set), McpWorldRpc.ToolText(set));
        Assert.Equal(host.Dirt, host.Voxels.Cell(new Int3(3, 20, 3)).Material, "cell must be dirt after edit");

        using var big = McpWorldRpc.CallTool(server, session, "world.edit",
            "{\"op\":\"fill\",\"x1\":0,\"y1\":0,\"z1\":0,\"x2\":100,\"y2\":0,\"z2\":100,\"material\":\"test:dirt\"}");
        Assert.True(McpWorldRpc.IsToolError(big), "box over 4096 cells must be rejected");

        using var unknown = McpWorldRpc.CallTool(server, session, "world.edit",
            "{\"op\":\"set\",\"x1\":3,\"y1\":21,\"z1\":3,\"x2\":3,\"y2\":21,\"z2\":3,\"material\":\"test:nope\"}");
        Assert.True(McpWorldRpc.IsToolError(unknown), "unknown material must be rejected");
    }

    [Test]
    public void McpWorldEntitiesQueryListsAllAndFiltersByComponent()
    {
        var (host, server, session) = Setup();
        Entity a = host.Entities.Create();
        Entity b = host.Entities.Create();
        host.Entities.Create();
        host.Entities.Set(a, new McpWorldHealth { Hp = 5 });
        host.Entities.Set(b, new McpWorldHealth { Hp = 7 });

        using var all = McpWorldRpc.CallTool(server, session, "entities.query", "{}");
        Assert.False(McpWorldRpc.IsToolError(all), McpWorldRpc.ToolText(all));
        using (JsonDocument d = JsonDocument.Parse(McpWorldRpc.ToolText(all)))
            Assert.Equal(3, d.RootElement.GetProperty("total").GetInt32(), "unfiltered query must list all alive entities");

        using var filtered = McpWorldRpc.CallTool(server, session, "entities.query", "{\"components\":[\"test.health\"]}");
        Assert.False(McpWorldRpc.IsToolError(filtered), McpWorldRpc.ToolText(filtered));
        using (JsonDocument d = JsonDocument.Parse(McpWorldRpc.ToolText(filtered)))
            Assert.Equal(2, d.RootElement.GetProperty("total").GetInt32(), "component filter must match only components holders");

        using var unknown = McpWorldRpc.CallTool(server, session, "entities.query", "{\"components\":[\"nope\"]}");
        Assert.True(McpWorldRpc.IsToolError(unknown), "unknown component must be rejected");
    }

    [Test]
    public void McpWorldEntitiesGetRendersComponents()
    {
        var (host, server, session) = Setup();
        Entity e = host.Entities.Create();
        host.Entities.Set(e, new McpWorldHealth { Hp = 9 });

        using var doc = McpWorldRpc.CallTool(server, session, "entities.get",
            "{\"index\":" + e.Index + ",\"generation\":" + e.Generation + "}");
        Assert.False(McpWorldRpc.IsToolError(doc), McpWorldRpc.ToolText(doc));
        Assert.True(McpWorldRpc.ToolText(doc).Contains("test.health"), "entity must render its component");

        host.Entities.Destroy(e);
        using var dead = McpWorldRpc.CallTool(server, session, "entities.get",
            "{\"index\":" + e.Index + ",\"generation\":" + e.Generation + "}");
        Assert.True(McpWorldRpc.IsToolError(dead), "dead entity must be reported as an error");
    }

    [Test]
    public void McpWorldSimStepAdvancesOnlyAfterPump()
    {
        var (host, server, session) = Setup();
        ulong before = host.Simulation.Clock.TickNumber;

        var task = McpWorldRpc.Start(server, session, "tools/call",
            "{\"name\":\"sim.control\",\"arguments\":{\"action\":\"step\",\"ticks\":5}}");
        Assert.True(host.Simulation.Clock.TickNumber == before, "step must not run before the host thread pumps");
        Assert.False(task.IsCompleted, "host-thread tool must wait for pumping");

        using var doc = McpWorldRpc.Await(server, task);
        Assert.False(McpWorldRpc.IsToolError(doc), McpWorldRpc.ToolText(doc));
        Assert.True(host.Simulation.Clock.TickNumber == before + 5, "step 5 must advance the tick by 5");
    }

    [Test]
    public void McpWorldResourceSummaryReads()
    {
        var (_, server, session) = Setup();
        using var doc = McpWorldRpc.Call(server, session, "resources/read", "{\"uri\":\"redstrata://world/summary\"}");
        Assert.False(McpWorldRpc.IsToolError(doc), "resource read must succeed");
        JsonElement contents = doc.RootElement.GetProperty("result").GetProperty("contents");
        Assert.True(contents.GetArrayLength() > 0, "summary must return contents");
    }

    [Test]
    public void McpWorldInvalidArgumentsAreErrors()
    {
        var (_, server, session) = Setup();
        using var missing = McpWorldRpc.CallTool(server, session, "world.cell", "{\"x\":1,\"z\":1}");
        Assert.True(McpWorldRpc.IsToolError(missing), "missing y must be an error");

        using var wrongType = McpWorldRpc.CallTool(server, session, "world.cell", "{\"x\":\"a\",\"y\":1,\"z\":1}");
        Assert.True(McpWorldRpc.IsToolError(wrongType), "non-numeric x must be an error");

        using var far = McpWorldRpc.CallTool(server, session, "world.raycast",
            "{\"origin\":[0,0,0],\"direction\":[0,1,0],\"maxDistance\":100000,\"mask\":\"solid\"}");
        Assert.True(McpWorldRpc.IsToolError(far), "maxDistance above 512 must be an error");

        using var badControl = McpWorldRpc.CallTool(server, session, "sim.control", "{\"action\":\"explode\"}");
        Assert.True(McpWorldRpc.IsToolError(badControl), "unknown sim action must be an error");
    }
}
