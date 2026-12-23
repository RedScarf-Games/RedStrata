using System;
using RedStrata.Core.Mathematics;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Meshing;

/// <summary>
/// Builds renderable vertex lists for one 16×16×16 section. Reads an 18×18×18 appearance cache
/// (the section plus a one-cell border) so face culling and ambient occlusion need no world queries.
/// Instances hold scratch buffers and are not thread-safe; use one mesher per worker.
/// </summary>
public sealed partial class SectionMesher
{
    /// <summary>Edge length of a section in cells.</summary>
    public const int SectionSize = 16;

    private const int CacheDim = 18;
    private const int CacheCount = CacheDim * CacheDim * CacheDim;

    /// <summary>Index step per axis (X, Y, Z) in the cache.</summary>
    private static readonly int[] Stride = { 1, CacheDim, CacheDim * CacheDim };

    private readonly IVoxelQuery? _world;
    private readonly WorldLayout _layout;
    private readonly AppearanceResolver? _appearance;
    private readonly IVoxelLightQuery? _lightQuery;
    private readonly MaterialRegistry? _materials;
    private SectionInput? _ownInput;

    // Views onto the SectionInput currently being meshed; set by BuildFromInput only.
    private VoxelAppearance[] _cache = Array.Empty<VoxelAppearance>();
    private bool[] _opaque = Array.Empty<bool>();
    private byte[] _light = Array.Empty<byte>();
    private SmoothCell[]? _smooth; // null if nothing in the input is smooth
    private readonly VoxelAppearance[] _maskApp = new VoxelAppearance[SectionSize * SectionSize];
    private readonly byte[] _maskAo = new byte[SectionSize * SectionSize];
    private readonly byte[] _maskLight = new byte[SectionSize * SectionSize];
    private readonly bool[] _maskSet = new bool[SectionSize * SectionSize];

    /// <summary>Creates a mesher that reads cells from <paramref name="world"/> and resolves them with <paramref name="appearance"/>.</summary>
    /// <param name="world">Cells.</param>
    /// <param name="layout">Range of the world.</param>
    /// <param name="appearance">Looks.</param>
    /// <param name="light">Null means sky 15 everywhere.</param>
    /// <param name="materials">Those of the world. Needed for <see cref="MaterialFlags.Smooth"/> land; without it, it is drawn in steps.</param>
    public SectionMesher(IVoxelQuery world, WorldLayout layout, AppearanceResolver appearance, IVoxelLightQuery? light = null, MaterialRegistry? materials = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(appearance);
        _world = world;
        _layout = layout;
        _appearance = appearance;
        _lightQuery = light;
        _materials = materials;
    }

    /// <summary>Creates a world-less mesher for worker threads: it can only run <see cref="BuildFromInput"/>; <see cref="Gather"/> and <see cref="Build"/> throw.</summary>
    public SectionMesher(WorldLayout layout)
    {
        _layout = layout;
    }

    internal WorldLayout Layout => _layout;

    /// <summary>
    /// Meshes section (<paramref name="cx"/>, <paramref name="sy"/>, <paramref name="cz"/>) into <paramref name="output"/>,
    /// replacing its previous contents. Cells with <see cref="VoxelRenderMode.Surface"/> are left out. Sections outside the layout produce no vertices.
    /// </summary>
    public void Build(int cx, int sy, int cz, MeshBuffer output)
    {
        ArgumentNullException.ThrowIfNull(output);
        _ownInput ??= new SectionInput();
        Gather(cx, sy, cz, _ownInput);
        BuildFromInput(_ownInput, output);
    }

    /// <summary>
    /// Owner-thread step: reads the world, appearance resolver and light query into <paramref name="input"/>.
    /// Sections outside the layout leave <see cref="SectionInput.HasData"/> false. Throws on a world-less mesher.
    /// </summary>
    public void Gather(int cx, int sy, int cz, SectionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (_world is null || _appearance is null)
        {
            throw new InvalidOperationException("This SectionMesher has no world; it can only call BuildFromInput.");
        }

        input.Begin(cx, sy, cz);
        input.HasData = SectionInRange(_layout, sy);
        if (input.HasData)
        {
            FillCache(cx * SectionSize, sy * SectionSize, cz * SectionSize, input);
        }
    }

    /// <summary>
    /// Pure meshing step: reads only <paramref name="input"/> and this instance's scratch, so it may run on a worker.
    /// One mesher per thread; <paramref name="input"/> must not change while this runs.
    /// </summary>
    public void BuildFromInput(SectionInput input, MeshBuffer output)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        output.Clear();
        if (!input.HasData)
        {
            return;
        }

        _cache = input.Appearance;
        _opaque = input.Opaque;
        _light = input.Light;
        _smooth = input.HasSmooth ? input.Smooth : null;
        for (int axis = 0; axis < 3; axis++)
        {
            for (int sign = -1; sign <= 1; sign += 2)
            {
                for (int d = 0; d < SectionSize; d++)
                {
                    SliceFaces(axis, sign, d, output);
                }
            }
        }

        EmitCrosses(output);
        _cache = Array.Empty<VoxelAppearance>();
        _opaque = Array.Empty<bool>();
        _light = Array.Empty<byte>();
        _smooth = null;
    }

    /// <summary>True when section index <paramref name="sy"/> overlaps the layout's vertical range.</summary>
    public static bool SectionInRange(WorldLayout layout, int sy)
    {
        return sy >= MinSection(layout) && sy < MaxSectionExclusive(layout);
    }

    /// <summary>Lowest section index that overlaps the layout (inclusive).</summary>
    public static int MinSection(WorldLayout layout) => FloorDiv(layout.MinY, SectionSize);

    /// <summary>One past the highest section index that overlaps the layout.</summary>
    public static int MaxSectionExclusive(WorldLayout layout) => -FloorDiv(-layout.MaxY, SectionSize);

    private static int FloorDiv(int a, int b)
    {
        return a >= 0 ? a / b : -((-a + b - 1) / b);
    }

    private static int CacheIndex(int x, int y, int z)
    {
        return (x + 1) + (y + 1) * CacheDim + (z + 1) * CacheDim * CacheDim;
    }

    private void FillCache(int ox, int oy, int oz, SectionInput input)
    {
        SmoothCell[]? smooth = _materials is { HasSmooth: true } ? input.UseSmooth() : null;
        for (int lz = -1; lz <= SectionSize; lz++)
        {
            for (int ly = -1; ly <= SectionSize; ly++)
            {
                int wy = oy + ly;
                for (int lx = -1; lx <= SectionSize; lx++)
                {
                    int i = CacheIndex(lx, ly, lz);
                    VoxelAppearance app = default;
                    byte cellFill = 0;
                    SmoothCell solid = default;
                    if (_layout.ContainsY(wy))
                    {
                        CellInfo info = _world!.Cell(new Int3(ox + lx, wy, oz + lz));
                        app = _appearance!(in info);
                        cellFill = info.Fill;
                        if (smooth is not null)
                        {
                            solid = SmoothCell.Of(in info, _materials!);
                        }
                    }

                    if (smooth is not null)
                    {
                        smooth[SectionInput.SmoothIndex(lx, ly, lz)] = solid;
                        input.HasSmooth |= solid.IsSmooth;
                    }

                    input.Appearance[i] = app;
                    input.Light[i] = _lightQuery is null ? (byte)0x0F : _lightQuery.LightAt(new Int3(ox + lx, wy, oz + lz));
                    input.Opaque[i] = app.Mode == VoxelRenderMode.Opaque;
                    if (app.Mode == VoxelRenderMode.Surface)
                    {
                        input.HasSurface |= (lx | ly | lz) is >= 0 and < SectionSize; // not for the cells around the section
                        input.Opaque[i] = cellFill == 0;
                        if (cellFill != 0)
                        {
                            input.SetFill(i, cellFill);
                        }
                    }
                }
            }
        }

        if (smooth is not null)
        {
            FillSmoothLayer(ox, oy, oz, -SmoothLand.ReachY, input, smooth);
            FillSmoothLayer(ox, oy, oz, SectionSize - 1 + SmoothLand.ReachY, input, smooth);
        }
    }

    private void FillSmoothLayer(int ox, int oy, int oz, int ly, SectionInput input, SmoothCell[] smooth)
    {
        bool inside = _layout.ContainsY(oy + ly);
        for (int lz = -1; lz <= SectionSize; lz++)
        {
            for (int lx = -1; lx <= SectionSize; lx++)
            {
                SmoothCell cell = inside ? SmoothCell.Of(_world!.Cell(new Int3(ox + lx, oy + ly, oz + lz)), _materials!) : default;
                smooth[SectionInput.SmoothIndex(lx, ly, lz)] = cell;
                input.HasSmooth |= cell.IsSmooth;
            }
        }
    }
}
