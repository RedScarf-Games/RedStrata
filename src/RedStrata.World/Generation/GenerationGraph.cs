using System;
using System.Collections.Generic;
using RedStrata.World;

namespace RedStrata.World.Generation;

/// <summary>Thrown when a generator's stage set is invalid.</summary>
public sealed class GenerationGraphException(string message) : Exception(message);

/// <summary>
/// Collects the stages of one generator, validates them and compiles a <see cref="GeneratedField"/>.
/// Column stages are topologically sorted by their <see cref="IColumnStage.Requires"/> lists, with registration
/// order as the tie-break. Material and fluid stages keep registration order (first claim wins).
/// </summary>
public sealed class GenerationGraph
{
    private readonly List<IColumnStage> _columns = new();
    private readonly List<IMaterialStage> _materials = new();
    private readonly List<IFluidStage> _fluids = new();
    private bool _compiled;

    public GenerationGraph(GeneratorKey key, ulong seed, WorldLayout layout, MaterialRegistry materials)
    {
        ArgumentNullException.ThrowIfNull(materials);
        Key = key;
        Seed = seed;
        Layout = layout;
        Materials = materials;
    }

    public GeneratorKey Key { get; }
    public ulong Seed { get; }
    public WorldLayout Layout { get; }
    public MaterialRegistry Materials { get; }
    public bool IsCompiled => _compiled;

    public GenerationGraph AddColumn(IColumnStage stage)
    {
        ThrowIfCompiled();
        ArgumentNullException.ThrowIfNull(stage);
        _columns.Add(stage);
        return this;
    }

    public GenerationGraph AddMaterial(IMaterialStage stage)
    {
        ThrowIfCompiled();
        ArgumentNullException.ThrowIfNull(stage);
        _materials.Add(stage);
        return this;
    }

    public GenerationGraph AddFluid(IFluidStage stage)
    {
        ThrowIfCompiled();
        ArgumentNullException.ThrowIfNull(stage);
        _fluids.Add(stage);
        return this;
    }

    /// <summary>Validates the graph and returns the column stage names in execution order.</summary>
    public string[] Validate()
    {
        IColumnStage[] ordered = Sort();
        string[] names = new string[ordered.Length];
        for (int i = 0; i < ordered.Length; i++) names[i] = ordered[i].Name;
        return names;
    }

    /// <summary>Validates and produces the field. The graph cannot be modified afterwards.</summary>
    public GeneratedField Compile()
    {
        IColumnStage[] ordered = Sort();
        var materials = _materials.ToArray();
        var fluids = _fluids.ToArray();
        var context = new StageContext(Seed, Layout, Materials, new SharedCache2D<double>());
        _compiled = true;
        return new GeneratedField(Key, ordered, materials, fluids, context);
    }

    /// <summary>Runs a generator's Build on a fresh graph and compiles it.</summary>
    public static GeneratedField Create(IWorldGenerator generator, ulong seed, WorldLayout layout, MaterialRegistry materials)
    {
        ArgumentNullException.ThrowIfNull(generator);
        var g = new GenerationGraph(generator.Key, seed, layout, materials);
        generator.Build(g);
        return g.Compile();
    }

    private void ThrowIfCompiled()
    {
        if (_compiled) throw new InvalidOperationException("The generation graph has already been compiled.");
    }

    private IColumnStage[] Sort()
    {
        if (_materials.Count == 0)
            throw new GenerationGraphException("Generator '" + Key + "' has no material stage.");

        var allNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (IColumnStage s in _columns) Register(allNames, s.Name, s.Radius);
        foreach (IMaterialStage s in _materials) Register(allNames, s.Name, s.Radius);
        foreach (IFluidStage s in _fluids) Register(allNames, s.Name, s.Radius);

        int n = _columns.Count;
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < n; i++) index[_columns[i].Name] = i;

        var deps = new int[n][];
        for (int i = 0; i < n; i++)
        {
            string[] requires = _columns[i].Requires ?? Array.Empty<string>();
            deps[i] = new int[requires.Length];
            for (int j = 0; j < requires.Length; j++)
            {
                if (!index.TryGetValue(requires[j], out int d))
                    throw new GenerationGraphException("Stage '" + _columns[i].Name + "' requires unknown column stage '" + requires[j] + "'.");
                if (d == i)
                    throw new GenerationGraphException("Stage '" + _columns[i].Name + "' requires itself.");
                deps[i][j] = d;
            }
        }

        var done = new bool[n];
        var result = new IColumnStage[n];
        for (int placed = 0; placed < n; placed++)
        {
            int pick = -1;
            for (int i = 0; i < n && pick < 0; i++)
            {
                if (done[i]) continue;
                bool ready = true;
                foreach (int d in deps[i])
                {
                    if (!done[d]) { ready = false; break; }
                }
                if (ready) pick = i;
            }
            if (pick < 0)
            {
                throw new GenerationGraphException("Cycle detected among column stages of '" + Key + "'.");
            }
            done[pick] = true;
            result[placed] = _columns[pick];
        }
        return result;
    }

    private static void Register(HashSet<string> names, string name, int radius)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new GenerationGraphException("Stage names must not be empty.");
        if (radius < 0)
            throw new GenerationGraphException("Stage '" + name + "' has negative radius " + radius + ".");
        if (!names.Add(name))
            throw new GenerationGraphException("Duplicate stage name '" + name + "'.");
    }
}
