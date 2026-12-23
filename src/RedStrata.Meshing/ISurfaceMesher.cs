using System;
using RedStrata.World;
using RedStrata.World.Voxels;

namespace RedStrata.Meshing;

/// <summary>
/// Makes the mesh of all cells with <see cref="VoxelRenderMode.Surface"/>, which the cube mesher leaves out. Every worker context
/// has its own instance and reuses it, so it may keep scratch memory; it must not allocate once that has grown.
/// </summary>
public interface ISurfaceMesher
{
    /// <summary>
    /// Adds the faces of the 16 x 16 x 16 cells of one section to an empty mesh. The cells around it are there to be read only.
    /// Runs on a worker and must not touch the world. Not called for a section without surface cells.
    /// </summary>
    void Build(in SurfaceInput input, SurfaceMesh output);
}

/// <summary>
/// What a surface mesher may read: one section and one cell around it. Coordinates go from -1 to 16; other ones throw or read a
/// different cell.
/// </summary>
public readonly ref struct SurfaceInput
{
    private readonly SectionInput _input;

    /// <summary>Views a snapshot of <see cref="SectionMesher.Gather"/>, for a mesher that is used without a view.</summary>
    public SurfaceInput(SectionInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        _input = input;
    }

    /// <summary>The arrays behind it, for the mesher of the engine.</summary>
    internal SectionInput Cells => _input;

    /// <summary>Section position: cell x divided by 16.</summary>
    public int Cx => _input.Cx;

    /// <summary>Section position: cell y divided by 16.</summary>
    public int Sy => _input.Sy;

    /// <summary>Section position: cell z divided by 16.</summary>
    public int Cz => _input.Cz;

    /// <summary>Look of a cell.</summary>
    public VoxelAppearance Look(int x, int y, int z) => _input.Appearance[Index(x, y, z)];

    /// <summary>Height of the land in a surface cell in 1/256 m; 0 means that it is full. Always 0 for other cells.</summary>
    public byte Fill(int x, int y, int z) => _input.Fill[Index(x, y, z)];

    /// <summary>The cell hides everything behind it: an opaque cube or a full surface cell.</summary>
    public bool IsFull(int x, int y, int z) => _input.Opaque[Index(x, y, z)];

    /// <summary>Height up to which a cell is solid in 1/256 m, 0 to 256. Cubes that one can see through count as empty.</summary>
    public int Height(int x, int y, int z)
    {
        int at = Index(x, y, z);
        return _input.Opaque[at] ? SurfaceVertex.UnitsPerMetre : _input.Fill[at];
    }

    /// <summary>Light in a cell: low nibble sky, high nibble block light. Without light in the world 15 and 0.</summary>
    public byte Light(int x, int y, int z) => _input.Light[Index(x, y, z)];

    /// <summary>
    /// What <see cref="SmoothLand"/> has to know of a cell. Open for all cells if none of the section and around it is <see cref="MaterialFlags.Smooth"/>.
    /// Here y may also be -2 and 17.
    /// </summary>
    public SmoothCell Smooth(int x, int y, int z) => _input is { HasSmooth: true, Smooth: { } cells } ? cells[SectionInput.SmoothIndex(x, y, z)] : default;

    /// <summary>
    /// The block around a cell of the section, 0 to 15, for <see cref="SmoothLand.Shape"/> and <see cref="SmoothLand.TryGetSide"/>. False, and nothing is
    /// written, if there is no smooth land.
    /// </summary>
    public bool TryCopyBlock(int x, int y, int z, Span<SmoothCell> block)
    {
        if (_input is not { HasSmooth: true, Smooth: { } cells })
        {
            return false;
        }

        SmoothLand.Copy(cells, SectionInput.SmoothIndex(x, y, z), SectionInput.SmoothStepY, SectionInput.SmoothStepZ, block);
        return true;
    }

    private static int Index(int x, int y, int z) => x + 1 + ((y + 1) * SectionInput.Dim) + ((z + 1) * SectionInput.Dim * SectionInput.Dim);
}
