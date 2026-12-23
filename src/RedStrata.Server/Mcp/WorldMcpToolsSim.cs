using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using RedStrata.Core.Diagnostics;
using RedStrata.Mcp.Schema;
using RedStrata.Mcp.Tools;
using RedStrata.Server.Players;
using RedStrata.Simulation;

namespace RedStrata.Server.Mcp;

/// <summary>Simulation, player and save tools.</summary>
internal static class WorldMcpToolsSim
{
    private const int MaxStepTicks = 1000;

    /// <summary>Player names that the answer of a failed save lists.</summary>
    private const int MaxNamesInError = 8;

    /// <summary>Registers sim.systems, sim.control, server.players (when available) and server.save.</summary>
    internal static void Register(McpToolRegistry registry, IWorldToolHost host)
    {
        registry.Register("sim.systems", "List simulation systems",
            "Lists simulation systems with phase, cadence and timing statistics.",
            McpSchema.Object().AdditionalProperties(false),
            readOnly: true, destructive: false,
            handler: (args, ctx) => Systems(host), runOnHostThread: true);

        registry.Register("sim.control", "Control simulation",
            "Pauses, resumes or steps the simulation clock. Step advances N ticks (max 1000) while paused or running.",
            McpSchema.Object()
                .Property("action", McpSchema.OneOf("pause", "resume", "step").Describe("Control action."), true)
                .Property("ticks", McpSchema.Integer().Range(1, MaxStepTicks).Describe("Ticks to step (default 1)."))
                .AdditionalProperties(false),
            readOnly: false, destructive: true,
            handler: (args, ctx) => Control(args, host), runOnHostThread: true);

        if (host.Players != null)
        {
            registry.Register("server.players", "List players",
                "Lists connected players with name, network id and position.",
                McpSchema.Object().AdditionalProperties(false),
                readOnly: true, destructive: false,
                handler: (args, ctx) => Players(host), runOnHostThread: true);
        }

        registry.Register("server.save", "Save world",
            "Saves all dirty world data to disk now.",
            McpSchema.Object().AdditionalProperties(false),
            readOnly: false, destructive: true,
            handler: (args, ctx) => Save(host, ctx.Logger), runOnHostThread: true);
    }

    private static Task<McpToolResult> Systems(IWorldToolHost host)
    {
        var list = new List<SystemInfo>();
        host.Simulation.DescribeSystems(list);
        string json = WorldMcpJson.Build(w =>
        {
            w.WriteStartArray("systems");
            for (int i = 0; i < list.Count; i++)
            {
                SystemInfo s = list[i];
                w.WriteStartObject();
                w.WriteString("name", s.Name);
                w.WriteNumber("phase", (int)s.Phase);
                w.WriteNumber("every", s.Cadence.Every);
                w.WriteNumber("offset", s.Cadence.Offset);
                w.WriteNumber("avgMs", s.AvgMs);
                w.WriteNumber("maxMs", s.MaxMs);
                w.WriteNumber("runs", s.Runs);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        });
        return WorldMcpJson.Reply(json);
    }

    private static Task<McpToolResult> Control(McpArgs args, IWorldToolHost host)
    {
        string action = args.RequireString("action", 16);
        SimulationHost sim = host.Simulation;
        switch (action)
        {
            case "pause":
                sim.Pause();
                break;
            case "resume":
                sim.Resume();
                break;
            case "step":
                int ticks = args.OptionalInt("ticks", 1, 1, MaxStepTicks);
                sim.RunFor(ticks);
                break;
            default:
                throw new McpArgumentException("Unknown action: " + action);
        }
        string json = WorldMcpJson.Build(w =>
        {
            w.WriteString("action", action);
            w.WriteNumber("tick", sim.Clock.TickNumber);
            w.WriteBoolean("paused", sim.Clock.Paused);
        });
        return WorldMcpJson.Reply(json);
    }

    private static Task<McpToolResult> Players(IWorldToolHost host)
    {
        IReadOnlyList<PlayerInfo>? players = host.Players;
        string json = WorldMcpJson.Build(w =>
        {
            w.WriteStartArray("players");
            if (players != null)
            {
                for (int i = 0; i < players.Count; i++)
                {
                    PlayerInfo p = players[i];
                    w.WriteStartObject();
                    w.WriteString("name", p.Name);
                    w.WriteNumber("netId", p.NetId);
                    WorldMcpJson.WriteDouble3(w, "position", p.Position);
                    w.WriteEndObject();
                }
            }
            w.WriteEndArray();
        });
        return WorldMcpJson.Reply(json);
    }

    private static Task<McpToolResult> Save(IWorldToolHost host, Logger log)
    {
        try
        {
            host.SaveAll();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The client may be remote: the reason, which can contain file paths, goes to the log only.
            log.Error("The save did not write everything.", ex);
            return Task.FromResult(McpToolResult.Error(DescribeUnsaved(ex as WorldSaveException)));
        }

        return WorldMcpJson.Reply(WorldMcpJson.Build(w => w.WriteBoolean("saved", true)));
    }

    private static string DescribeUnsaved(WorldSaveException? failure)
    {
        var text = new StringBuilder("Not everything was saved.");
        if (failure is not null)
        {
            int players = failure.Players.Count;
            if (players > 0)
            {
                text.Append(" Player records not written: ").Append(players).Append(" (");
                for (int i = 0; i < Math.Min(players, MaxNamesInError); i++)
                {
                    if (i > 0) text.Append(", ");
                    PlayerNames.AppendQuoted(text, failure.Players[i]);
                }

                if (players > MaxNamesInError) text.Append(", and ").Append(players - MaxNamesInError).Append(" more");
                text.Append(").");
            }

            if (failure.WorldFailed) text.Append(" Regions with unwritten changes: ").Append(failure.UnsavedRegions).Append('.');
            else text.Append(" The world itself was saved.");
        }

        return text.Append(" The rest stays in memory and the next save tries it again. The reason is in the server log.").ToString();
    }
}
