using System;
using RedStrata.Lighting;
using RedStrata.Meshing;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.View;

/// <summary>Makes the contexts in which sections are built. This is the place for other kinds of terrain mesh.</summary>
internal interface ISectionBuilder
{
    ISectionBuild CreateBuild();

    /// <summary>True if it is quick to see that the mesh has nothing to draw. Main thread; the surroundings must be ready.</summary>
    bool IsEmpty(SectionPos section);

    /// <summary>The world may change after this. Main thread, at the end of every update.</summary>
    void EndUpdate();
}

/// <summary>A reusable context for one section at a time.</summary>
internal interface ISectionBuild
{
    /// <summary>Result of the last <see cref="Build"/>.</summary>
    MeshBuffer Mesh { get; }

    /// <summary>Copies what the mesh depends on out of the world. Main thread.</summary>
    void Gather(SectionPos section);

    /// <summary>Builds the mesh from the copy. Worker thread; must not touch the world.</summary>
    void Build();

    /// <summary>The copy is not needed any more. Main thread, once after every <see cref="Gather"/>, also a failed one.</summary>
    void Release();
}

/// <summary>
/// Full cubes and plants from <see cref="SectionMesher"/>, and layered land from an <see cref="ISurfaceMesher"/>. Workers look up the appearance of the cells.
/// </summary>
internal sealed class CubeSectionBuilder(VoxelWorld voxels, BlockLooks looks, VoxelLightField? light, Func<ISurfaceMesher>? surface = null) : ISectionBuilder
{
    private const int Columns = 9;
    private const int Center = 4;
    private const int Size = SectionMesher.SectionSize;
    private const int Dim = SectionInput.Dim;

    private readonly SectionMesher _reader = new(voxels, voxels.Layout, looks.Appearance, light, voxels.Materials);
    private readonly CapturedColumns _captured = new(voxels);
    private readonly int _minSection = SectionMesher.MinSection(voxels.Layout);
    private readonly int _sectionCount = SectionMesher.MaxSectionExclusive(voxels.Layout) - SectionMesher.MinSection(voxels.Layout);

    public ISectionBuild CreateBuild() => new CubeBuild(this);

    public bool IsEmpty(SectionPos section)
    {
        CapturedColumn? column = _captured.Get(section.Cx, section.Cz);
        int index = section.Sy - _minSection;
        if (column is null || !TryGetLook(column, index, out VoxelAppearance look))
        {
            return false;
        }

        return look.Mode == VoxelRenderMode.Invisible
            || (look.Mode != VoxelRenderMode.Cross && (SectionInput.Hides(look.Mode, 0) || !SectionMesher.IsFaceVisible(look, look))
                && Hides(column, index + 1) && Hides(column, index - 1)
                && HidesSides(_captured.Get(section.Cx + 1, section.Cz)) && HidesSides(_captured.Get(section.Cx - 1, section.Cz))
                && HidesSides(_captured.Get(section.Cx, section.Cz + 1)) && HidesSides(_captured.Get(section.Cx, section.Cz - 1)));

        // The upper edges of smooth land are lower where the section above it is not full.
        bool HidesSides(CapturedColumn? neighbour) => Hides(neighbour, index) && (!voxels.Materials.HasSmooth || Hides(neighbour, index + 1));

        bool Hides(CapturedColumn? neighbour, int at) =>
            neighbour is not null && TryGetLook(neighbour, at, out VoxelAppearance other)
            && (SectionInput.Hides(other.Mode, 0) || (look.Mode != VoxelRenderMode.Surface && !SectionMesher.IsFaceVisible(look, other)));
    }

    public void EndUpdate() => _captured.Forget();

    /// <summary>The look of all cells of a section, if they are known to be equal.</summary>
    private bool TryGetLook(CapturedColumn column, int index, out VoxelAppearance look)
    {
        look = default;
        if ((uint)index >= (uint)_sectionCount)
        {
            return true;
        }

        if (!column.TryGetUniform(index, out CellInfo cell))
        {
            return false;
        }

        try
        {
            look = looks.Appearance(in cell);
            return true;
        }
        catch (Exception)
        {
            return false; // it throws again when the section is built, where errors are handled
        }
    }

    private sealed class CubeBuild(CubeSectionBuilder owner) : ISectionBuild
    {
        private readonly SectionInput _input = new();
        private readonly SectionMesher _mesher = new(owner._reader.Layout);
        private ISurfaceMesher? _surface;
        private readonly CellInfo[] _cells = new CellInfo[Size * Size * Size];
        private readonly CapturedColumn?[] _columns = new CapturedColumn?[Columns]; // x + 1 + 3 * (z + 1)

        public MeshBuffer Mesh { get; } = new();

        public void Gather(SectionPos section)
        {
            for (int i = 0; i < Columns; i++)
            {
                CapturedColumn? column = owner._captured.Get(section.Cx + (i % 3) - 1, section.Cz + (i / 3) - 1);
                if (column is null)
                {
                    // No terrain cache. The cells have to be read here, one by one.
                    Release();
                    owner._reader.Gather(section.Cx, section.Sy, section.Cz, _input);
                    return;
                }

                column.Users++;
                _columns[i] = column;
            }

            _input.Begin(section.Cx, section.Sy, section.Cz);
            if (owner.Light is { } field)
            {
                field.CopyAround(section.Cx, section.Sy, section.Cz, _input.Light);
            }
            else
            {
                _input.Light.AsSpan().Fill(0x0F);
            }
        }

        public void Build()
        {
            if (_columns[Center] is not null)
            {
                ReadLooks();
            }

            _mesher.BuildFromInput(_input, Mesh);
            if (_input.HasSurface)
            {
                _surface ??= owner.CreateSurfaceMesher();
                _surface.Build(new SurfaceInput(_input), Mesh.Surface);
            }
        }

        public void Release()
        {
            for (int i = 0; i < Columns; i++)
            {
                if (_columns[i] is { } column)
                {
                    _columns[i] = null;
                    owner._captured.Return(column);
                }
            }
        }

        /// <summary>Fills the section and one cell around it from the 27 sections there.</summary>
        private void ReadLooks()
        {
            for (int dz = -1; dz <= 1; dz++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    CapturedColumn column = _columns[dx + 1 + (3 * (dz + 1))]!;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        ReadLooks(column, _input.Sy + dy - owner._minSection, dx, dy, dz);
                    }
                }
            }
        }

        private void ReadLooks(CapturedColumn column, int index, int dx, int dy, int dz)
        {
            (int x0, int x1) = Range(dx);
            (int y0, int y1) = Range(dy);
            (int z0, int z1) = Range(dz);
            bool inner = (dx | dy | dz) == 0;
            VoxelAppearance look = default;
            bool uniform = (uint)index >= (uint)owner._sectionCount;
            AppearanceResolver resolve = owner.Appearance;
            MaterialRegistry materials = owner.Materials;
            SmoothCell[]? smooth = materials.HasSmooth ? _input.UseSmooth() : null;
            SmoothCell land = default;
            if (!uniform && column.TryGetUniform(index, out CellInfo last))
            {
                look = resolve(in last);
                land = smooth is null ? default : SmoothCell.Of(in last, materials);
                uniform = true;
            }

            if (uniform)
            {
                bool opaque = SectionInput.Hides(look.Mode, 0); // a uniform section has no fill
                _input.HasSurface |= inner && look.Mode == VoxelRenderMode.Surface;
                _input.HasSmooth |= land.IsSmooth;
                for (int z = z0; z < z1; z++)
                {
                    for (int y = y0; y < y1; y++)
                    {
                        int at = InputIndex(x0, y, z);
                        _input.Appearance.AsSpan(at, x1 - x0).Fill(look);
                        _input.Opaque.AsSpan(at, x1 - x0).Fill(opaque);
                    }
                }

                if (smooth is not null)
                {
                    (y0, y1) = SmoothRange(dy);
                    for (int z = z0; z < z1; z++)
                    {
                        for (int y = y0; y < y1; y++)
                        {
                            smooth.AsSpan(SectionInput.SmoothIndex(x0, y, z), x1 - x0).Fill(land);
                        }
                    }
                }

                return;
            }

            column.ReadSection(index, _cells);
            bool first = true, hides = false;
            byte fill = 0;
            last = default;
            for (int z = z0; z < z1; z++)
            {
                for (int y = y0; y < y1; y++)
                {
                    int at = InputIndex(x0, y, z);
                    int from = ((y & 15) << 8) | ((z & 15) << 4);
                    for (int x = x0; x < x1; x++, at++)
                    {
                        ref readonly CellInfo cell = ref _cells[from | (x & 15)];
                        if (first || cell != last)
                        {
                            first = false;
                            last = cell;
                            look = resolve(in cell);
                            bool surface = look.Mode == VoxelRenderMode.Surface;
                            fill = surface ? cell.Fill : (byte)0;
                            hides = SectionInput.Hides(look.Mode, fill);
                            _input.HasSurface |= inner && surface;
                        }

                        _input.Appearance[at] = look;
                        _input.Opaque[at] = hides;
                        if (fill != 0)
                        {
                            _input.SetFill(at, fill);
                        }
                    }
                }
            }

            if (smooth is not null)
            {
                ReadSmooth(smooth, dx, dy, dz);
            }
        }

        /// <summary>From the cells of a section, for <see cref="SmoothLand"/>, which reads one cell further up and down than the rest.</summary>
        private void ReadSmooth(SmoothCell[] smooth, int dx, int dy, int dz)
        {
            (int x0, int x1) = Range(dx);
            (int y0, int y1) = SmoothRange(dy);
            (int z0, int z1) = Range(dz);
            MaterialRegistry materials = owner.Materials;
            CellInfo last = default; // air, open
            SmoothCell land = default;
            for (int z = z0; z < z1; z++)
            {
                for (int y = y0; y < y1; y++)
                {
                    int at = SectionInput.SmoothIndex(x0, y, z), from = ((y & 15) << 8) | ((z & 15) << 4);
                    for (int x = x0; x < x1; x++, at++)
                    {
                        ref readonly CellInfo cell = ref _cells[from | (x & 15)];
                        if (cell != last)
                        {
                            last = cell;
                            land = SmoothCell.Of(in cell, materials);
                            _input.HasSmooth |= land.IsSmooth;
                        }

                        smooth[at] = land;
                    }
                }
            }
        }

        /// <summary>The cells of a neighbour that are read, counted from the corner of the section.</summary>
        private static (int From, int To) Range(int d) => d < 0 ? (-1, 0) : d > 0 ? (Size, Size + 1) : (0, Size);

        private static (int From, int To) SmoothRange(int d) =>
            d < 0 ? (-SmoothLand.ReachY, 0) : d > 0 ? (Size, Size + SmoothLand.ReachY) : (0, Size);

        private static int InputIndex(int x, int y, int z) => x + 1 + ((y + 1) * Dim) + ((z + 1) * Dim * Dim);
    }

    /// <summary>Worker thread, once per context that meets layered land.</summary>
    private ISurfaceMesher CreateSurfaceMesher() =>
        surface is null ? new SteppedMesher() : surface() ?? throw new InvalidOperationException("WorldViewOptions.SurfaceMesher returned null.");

    private VoxelLightField? Light => light;

    private MaterialRegistry Materials => voxels.Materials;

    private AppearanceResolver Appearance => looks.Appearance;
}
