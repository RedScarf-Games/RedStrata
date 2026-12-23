using System;
using System.Collections.Generic;
using System.Runtime;
using System.Threading.Tasks;
using RedStrata.Core.Diagnostics;
using RedStrata.Mcp.Protocol;
using RedStrata.Mcp.Schema;
using RedStrata.Mcp.Tools;

namespace RedStrata.Mcp.BuiltIn;

/// <summary>
/// Registers the built-in, read-only engine tools: engine.info, engine.metrics, logs.tail and engine.gc.
/// None of them mutate engine state; engine.gc reports GC statistics and never forces a collection.
/// </summary>
public static class EngineTools
{
    private const int MaxTailCount = 1000;
    private const int DefaultTailCount = 100;

    /// <summary>Registers the built-in tools into <paramref name="registry"/>.</summary>
    /// <param name="registry">Target registry.</param>
    /// <param name="metrics">Metrics registry reported by engine.metrics.</param>
    /// <param name="logs">Ring sink read by logs.tail.</param>
    /// <param name="modules">Optional module names reported by engine.info.</param>
    public static void Register(McpToolRegistry registry, MetricsRegistry metrics, RingLogSink logs, IReadOnlyList<string>? modules = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(logs);

        var moduleNames = modules is null ? Array.Empty<string>() : Copy(modules);

        registry.Register(
            "engine.info", "Engine info", "Returns runtime, process and loaded module information.",
            McpSchema.Object().AdditionalProperties(false),
            readOnly: true, destructive: false,
            handler: (args, ctx) => Task.FromResult(Info(moduleNames)));

        registry.Register(
            "engine.metrics", "Engine metrics", "Lists metric values. Optional case-insensitive name filter.",
            McpSchema.Object()
                .Property("filter", McpSchema.String().MaxLength(128).Describe("Substring to match against metric names."))
                .AdditionalProperties(false),
            readOnly: true, destructive: false,
            handler: (args, ctx) =>
            {
                var filter = args.OptionalString("filter", string.Empty, 128);
                return Task.FromResult(Metrics(metrics, filter));
            });

        registry.Register(
            "logs.tail", "Tail logs", "Returns the most recent log lines from the in-memory ring buffer.",
            McpSchema.Object()
                .Property("count", McpSchema.Integer().Range(1, MaxTailCount).Describe("Number of lines to return (default 100)."))
                .Property("minLevel", McpSchema.OneOf("trace", "debug", "info", "warning", "error").Describe("Minimum level to include."))
                .Property("category", McpSchema.String().MaxLength(256).Describe("Category prefix filter."))
                .AdditionalProperties(false),
            readOnly: true, destructive: false,
            handler: (args, ctx) =>
            {
                int count = args.OptionalInt("count", DefaultTailCount, 1, MaxTailCount);
                string minLevel = args.OptionalOneOf("minLevel", "trace", "trace", "debug", "info", "warning", "error");
                string category = args.OptionalString("category", string.Empty, 256);
                return Task.FromResult(Tail(logs, count, minLevel, category));
            });

        registry.Register(
            "engine.gc", "GC statistics", "Reports garbage collector statistics. Does not force a collection.",
            McpSchema.Object().AdditionalProperties(false),
            readOnly: true, destructive: false,
            handler: (args, ctx) => Task.FromResult(Gc()));
    }

    private static string[] Copy(IReadOnlyList<string> modules)
    {
        int n = Math.Min(modules.Count, 256);
        var result = new string[n];
        for (int i = 0; i < n; i++) result[i] = modules[i] ?? string.Empty;
        return result;
    }

    private static McpToolResult Info(string[] modules)
    {
        var gcInfo = GCSettings.IsServerGC ? "server" : "workstation";
        string json = JsonRpc.Build(w =>
        {
            w.WriteStartObject();
            w.WriteString("runtime", Environment.Version.ToString());
            w.WriteString("os", Environment.OSVersion.VersionString);
            w.WriteString("machine", Environment.MachineName);
            w.WriteNumber("processors", Environment.ProcessorCount);
            w.WriteNumber("processId", Environment.ProcessId);
            w.WriteString("gcMode", gcInfo);
            w.WriteBoolean("is64BitProcess", Environment.Is64BitProcess);
            w.WriteStartArray("modules");
            foreach (var m in modules) w.WriteStringValue(m);
            w.WriteEndArray();
            w.WriteEndObject();
        });
        return McpToolResult.Ok(json, json);
    }

    private static McpToolResult Metrics(MetricsRegistry metrics, string filter)
    {
        var all = metrics.Describe();
        int shown = 0;
        string json = JsonRpc.Build(w =>
        {
            w.WriteStartObject();
            w.WriteStartArray("metrics");
            foreach (var kv in all)
            {
                if (filter.Length > 0 && kv.Key.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                shown++;
                w.WriteStartObject();
                w.WriteString("name", kv.Key);
                w.WriteString("value", kv.Value);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteNumber("count", shown);
            w.WriteEndObject();
        });
        return McpToolResult.Ok(json, json);
    }

    private static McpToolResult Tail(RingLogSink logs, int count, string minLevel, string category)
    {
        int minRank = LevelRank(minLevel);
        string[] lines = logs.Tail(MaxTailCount);
        var kept = new List<string>(Math.Min(count, lines.Length));
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (LevelRankOfLine(line) < minRank) continue;
            if (category.Length > 0 && !CategoryOf(line).StartsWith(category, StringComparison.OrdinalIgnoreCase)) continue;
            kept.Add(line);
        }
        int start = Math.Max(0, kept.Count - count);
        string json = JsonRpc.Build(w =>
        {
            w.WriteStartObject();
            w.WriteStartArray("lines");
            for (int i = start; i < kept.Count; i++) w.WriteStringValue(kept[i]);
            w.WriteEndArray();
            w.WriteNumber("count", kept.Count - start);
            w.WriteEndObject();
        });
        return McpToolResult.Ok(json, json);
    }

    private static McpToolResult Gc()
    {
        var info = GC.GetGCMemoryInfo();
        string json = JsonRpc.Build(w =>
        {
            w.WriteStartObject();
            w.WriteNumber("gen0Collections", GC.CollectionCount(0));
            w.WriteNumber("gen1Collections", GC.CollectionCount(1));
            w.WriteNumber("gen2Collections", GC.CollectionCount(2));
            w.WriteNumber("totalAllocatedBytes", GC.GetTotalAllocatedBytes(false));
            w.WriteNumber("managedHeapBytes", GC.GetTotalMemory(false));
            w.WriteNumber("heapSizeBytes", info.HeapSizeBytes);
            w.WriteNumber("totalAvailableMemoryBytes", info.TotalAvailableMemoryBytes);
            w.WriteNumber("pauseDurationMs", GC.GetTotalPauseDuration().TotalMilliseconds);
            w.WriteBoolean("isServerGc", GCSettings.IsServerGC);
            w.WriteString("latencyMode", GCSettings.LatencyMode.ToString());
            w.WriteEndObject();
        });
        return McpToolResult.Ok(json, json);
    }

    /// <summary>Maps a level token from a ring line (e.g. "WARN", "ERR") or a filter name to a rank.</summary>
    private static int LevelRank(string level) => level.ToUpperInvariant() switch
    {
        "TRACE" or "TRC" => 0,
        "DEBUG" or "DBG" => 1,
        "INFO" or "INF" => 2,
        "WARNING" or "WARN" or "WRN" => 3,
        "ERROR" or "ERR" => 4,
        _ => 0,
    };

    /// <summary>Line format is "HH:mm:ss.fff LEVEL [category] message".</summary>
    private static int LevelRankOfLine(string line)
    {
        int first = line.IndexOf(' ');
        if (first < 0) return 0;
        int second = line.IndexOf(' ', first + 1);
        string token = second < 0 ? line.Substring(first + 1) : line.Substring(first + 1, second - first - 1);
        return LevelRank(token);
    }

    private static string CategoryOf(string line)
    {
        int open = line.IndexOf('[');
        if (open < 0) return string.Empty;
        int close = line.IndexOf(']', open + 1);
        return close < 0 ? string.Empty : line.Substring(open + 1, close - open - 1);
    }
}
