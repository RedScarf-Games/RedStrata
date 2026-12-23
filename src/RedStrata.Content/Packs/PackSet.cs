using System;
using System.Collections.Generic;
using RedStrata.Content.Packs;

namespace RedStrata.Content;

/// <summary>
/// An ordered set of content packs. Load order: dependencies first (topological), then priority ascending,
/// then id ordinal. Later packs override earlier ones by key.
/// </summary>
public sealed class PackSet
{
    /// <summary>Maximum number of packs in one set.</summary>
    public const int MaxPacks = 256;

    private readonly List<ContentPack> _ordered;

    private PackSet(List<ContentPack> ordered)
    {
        _ordered = ordered;
    }

    /// <summary>Packs in load order (later overrides earlier).</summary>
    public IReadOnlyList<ContentPack> Packs => _ordered;

    /// <summary>
    /// Reads manifests from each source, validates them, and resolves load order.
    /// Packs that fail validation, duplicate ids (first wins, rest reported), missing dependencies, or
    /// dependency cycles are reported to <paramref name="diag"/> and excluded.
    /// </summary>
    public static PackSet Resolve(IEnumerable<IPackSource> sources, ContentDiagnostics diag)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(diag);
        var byId = new Dictionary<string, ContentPack>(StringComparer.Ordinal);
        int count = 0;
        foreach (IPackSource source in sources)
        {
            if (++count > MaxPacks)
            {
                diag.Error("", "too many packs (max " + MaxPacks + ")");
                break;
            }
            ContentPack? pack = ContentPack.Read(source, diag);
            if (pack is null) continue;
            if (byId.ContainsKey(pack.Id))
            {
                diag.Error("id", "duplicate pack id '" + pack.Id + "'");
                continue;
            }
            byId.Add(pack.Id, pack);
        }

        // Drop packs with missing dependencies until stable.
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (ContentPack pack in new List<ContentPack>(byId.Values))
            {
                foreach (string dep in pack.DependsOn)
                {
                    if (!byId.ContainsKey(dep))
                    {
                        diag.Error("dependsOn", "pack '" + pack.Id + "' needs missing pack '" + dep + "'");
                        byId.Remove(pack.Id);
                        changed = true;
                        break;
                    }
                }
            }
        }

        var ordered = TopologicalOrder(byId, diag);
        return new PackSet(ordered);
    }

    private static List<ContentPack> TopologicalOrder(Dictionary<string, ContentPack> byId, ContentDiagnostics diag)
    {
        var ids = new List<string>(byId.Keys);
        ids.Sort(StringComparer.Ordinal);
        var state = new Dictionary<string, byte>(StringComparer.Ordinal); // 1 = visiting, 2 = done
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<ContentPack>();
        var roots = new List<ContentPack>();
        foreach (string id in ids) Visit(id, byId, state, excluded, roots, diag, new List<string>());
        // Priority sort stable within dependency layers: repeatedly pick the lowest ready pack.
        var done = new HashSet<string>(StringComparer.Ordinal);
        var remaining = new List<ContentPack>();
        foreach (ContentPack p in roots) if (!excluded.Contains(p.Id)) remaining.Add(p);
        while (remaining.Count > 0)
        {
            int best = -1;
            for (int i = 0; i < remaining.Count; i++)
            {
                ContentPack c = remaining[i];
                bool ready = true;
                foreach (string d in c.DependsOn) if (!done.Contains(d)) { ready = false; break; }
                if (!ready) continue;
                if (best < 0 || Compare(c, remaining[best]) < 0) best = i;
            }
            if (best < 0) break; // unreachable after cycle detection
            result.Add(remaining[best]);
            done.Add(remaining[best].Id);
            remaining.RemoveAt(best);
        }
        return result;
    }

    private static int Compare(ContentPack a, ContentPack b)
    {
        int c = a.Priority.CompareTo(b.Priority);
        return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
    }

    private static void Visit(string id, Dictionary<string, ContentPack> byId, Dictionary<string, byte> state,
        HashSet<string> excluded, List<ContentPack> roots, ContentDiagnostics diag, List<string> path)
    {
        if (state.TryGetValue(id, out byte s))
        {
            if (s == 1)
            {
                diag.Error("dependsOn", "dependency cycle involving '" + id + "'");
                excluded.Add(id);
            }
            return;
        }
        state[id] = 1;
        path.Add(id);
        ContentPack pack = byId[id];
        foreach (string dep in pack.DependsOn)
        {
            Visit(dep, byId, state, excluded, roots, diag, path);
            if (excluded.Contains(dep)) excluded.Add(id);
        }
        path.RemoveAt(path.Count - 1);
        state[id] = 2;
        if (!excluded.Contains(id)) roots.Add(pack);
    }
}
