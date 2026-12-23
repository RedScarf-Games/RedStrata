using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RedStrata.Core.Diagnostics;
using RedStrata.Core.Mathematics;
using RedStrata.Entities;
using RedStrata.Entities.Serialization;
using RedStrata.Mcp.Server;
using RedStrata.Server.Mcp;
using RedStrata.Simulation;
using RedStrata.Testing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Server.Tests;

/// <summary>Blittable test component used by the McpWorld tests.</summary>
internal struct McpWorldHealth
{
    public int Hp;
}

/// <summary>Flat base field: solid stone below the surface, no cavities.</summary>
internal sealed class McpWorldFlatField : IBaseField
{
    private readonly Fixed _surface;
    private readonly MaterialId _stone;

    public McpWorldFlatField(Fixed surface, MaterialId stone)
    {
        _surface = surface;
        _stone = stone;
    }

    public GeneratorKey Key => new("test.flat", 1);

    public void SampleColumn(int x, int z, ref ColumnSample sample)
    {
        sample.Clear();
        sample.Surface = _surface;
        sample.FluidSurface = Fixed.Zero;
        sample.Biome = 0;
    }

    public MaterialId MaterialAt(int x, int y, int z, in ColumnSample sample) =>
        y < sample.Surface.CeilCell ? _stone : default;

    public MaterialId FluidAt(int x, int y, int z, in ColumnSample sample) => default;
}

/// <summary>Minimal <see cref="IWorldToolHost"/> over real engine objects.</summary>
internal sealed class McpWorldToolHost : IWorldToolHost
{
    public readonly MaterialRegistry Materials = new();
    public readonly MaterialId Stone;
    public readonly MaterialId Dirt;
    public readonly MaterialId Sand;
    public readonly ComponentCodecRegistry CodecRegistry = new();
    public readonly SimulationHost Sim;
    public readonly List<RegionPos> Regions = new();
    public int SaveCount;

    public McpWorldToolHost()
    {
        Stone = Materials.RegisterMaterial("test:stone", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
        Dirt = Materials.RegisterMaterial("test:dirt", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision);
        Materials.RegisterMaterial("test:water", MaterialFlags.Fluid);
        Sand = Materials.RegisterMaterial("test:sand", MaterialFlags.Solid | MaterialFlags.Opaque | MaterialFlags.Collision | MaterialFlags.Layered);
        Materials.Freeze();

        CodecRegistry.Register(ComponentCodec<McpWorldHealth>.Blittable("test.health", 1, ComponentCodecFlags.Replicated));
        CodecRegistry.Freeze();

        var voxels = new VoxelWorld(WorldLayout.Standard, Materials, new McpWorldFlatField(Fixed.FromCells(8), Stone));
        Sim = new SimulationHost(new SimulationOptions(), voxels);
    }

    public VoxelWorld Voxels => Sim.Voxels!;
    public SimulationHost Simulation => Sim;
    public EntityWorld Entities => Sim.Entities;
    public ComponentCodecRegistry Codecs => CodecRegistry;

    public bool TryGetPosition(Entity entity, out Double3 position)
    {
        position = default;
        return false;
    }

    public void CopyRegions(List<RegionPos> output) => output.AddRange(Regions);

    public void SaveAll() => SaveCount++;

    public IReadOnlyList<PlayerInfo>? Players => null;
}

/// <summary>JSON-RPC helpers that drive a real <see cref="McpServer"/> with host-thread pumping.</summary>
internal static class McpWorldRpc
{
    public static McpServer CreateServer(IWorldToolHost host, ILogSink? log = null)
    {
        var server = new McpServer(new McpServerOptions { Enabled = true }, new Logger(log ?? new RingLogSink(64), "mcp.world.test"));
        WorldMcpTools.Register(server.Tools, host);
        WorldMcpTools.RegisterResources(server.Resources, host);
        return server;
    }

    public static McpSession Initialize(McpServer server)
    {
        var session = McpSession.Create();
        var reply = server.HandleMessageAsync(
            "{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}",
            session, CancellationToken.None).GetAwaiter().GetResult();
        Assert.NotNull(reply, "initialize must reply");
        return session;
    }

    /// <summary>Starts a JSON-RPC request without pumping the host thread.</summary>
    public static Task<string?> Start(McpServer server, McpSession session, string method, string paramsJson)
    {
        string body = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + method + "\",\"params\":" + paramsJson + "}";
        return server.HandleMessageAsync(body, session, CancellationToken.None);
    }

    /// <summary>Sends a request and pumps the host thread until the reply arrives.</summary>
    public static JsonDocument Call(McpServer server, McpSession session, string method, string paramsJson)
    {
        Task<string?> task = Start(server, session, method, paramsJson);
        return Await(server, task);
    }

    public static JsonDocument CallTool(McpServer server, McpSession session, string name, string argumentsJson) =>
        Call(server, session, "tools/call", "{\"name\":\"" + name + "\",\"arguments\":" + argumentsJson + "}");

    public static JsonDocument Await(McpServer server, Task<string?> task)
    {
        var clock = Stopwatch.StartNew();
        while (!task.IsCompleted)
        {
            server.PumpHostThread(TimeSpan.FromMilliseconds(5));
            Thread.Sleep(1);
            if (clock.Elapsed > TimeSpan.FromSeconds(10)) Assert.Fail("Timed out waiting for MCP reply");
        }
        string? json = task.GetAwaiter().GetResult();
        Assert.NotNull(json, "Expected a response");
        return JsonDocument.Parse(json!);
    }

    /// <summary>Text of the first content item of a tools/call result.</summary>
    public static string ToolText(JsonDocument doc)
    {
        JsonElement result = doc.RootElement.GetProperty("result");
        return result.GetProperty("content")[0].GetProperty("text").GetString() ?? string.Empty;
    }

    public static bool IsToolError(JsonDocument doc)
    {
        JsonElement root = doc.RootElement;
        if (root.TryGetProperty("error", out _)) return true;
        return root.GetProperty("result").TryGetProperty("isError", out JsonElement e) && e.GetBoolean();
    }
}
