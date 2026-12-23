using System;
using RedStrata.World.Voxels;

namespace RedStrata.Meshing;

/// <summary>
/// The 18×18×18 snapshot (section plus a one-cell border) that <see cref="SectionMesher.BuildFromInput"/> meshes.
/// Filled on the owner thread by <see cref="SectionMesher.Gather"/>, then read by one worker.
/// Allocate once and reuse; the caller owns pooling. A SectionInput must not be mutated
/// (gathered into or reset) while a worker is building from it.
/// </summary>
public sealed class SectionInput
{
    /// <summary>Cells per axis including the border.</summary>
    public const int Dim = 18;

    /// <summary>Total cells in the snapshot.</summary>
    public const int Count = Dim * Dim * Dim;

    // Smooth land reads two cells up and down, so its array has two more layers and places of its own.
    internal const int SmoothDimY = Size + (2 * SmoothLand.ReachY);
    internal const int SmoothStepY = Dim;
    internal const int SmoothStepZ = Dim * SmoothDimY;
    internal const int SmoothCount = SmoothStepZ * Dim;

    private const int Size = Dim - 2;

    internal readonly VoxelAppearance[] Appearance = new VoxelAppearance[Count];
    internal readonly bool[] Opaque = new bool[Count];
    internal readonly byte[] Light = new byte[Count];

    /// <summary>Fills of the surface cells, 0 everywhere else. Written with <see cref="SetFill"/>.</summary>
    internal readonly byte[] Fill = new byte[Count];

    private bool _hasFill;

    /// <summary>What <see cref="SmoothLand"/> needs of all cells, by <see cref="SmoothIndex"/>. Null in a world without a smooth material, which never pays for it.</summary>
    internal SmoothCell[]? Smooth { get; private set; }

    /// <summary>A cell, maybe one of the border, is smooth land.</summary>
    internal bool HasSmooth { get; set; }

    /// <summary>A cell, maybe one of the border, has the mode <see cref="VoxelRenderMode.Surface"/>. Otherwise there is nothing for an <see cref="ISurfaceMesher"/>.</summary>
    public bool HasSurface { get; internal set; }

    /// <summary>Section X coordinate of the gathered data.</summary>
    public int Cx { get; internal set; }

    /// <summary>Section vertical index of the gathered data.</summary>
    public int Sy { get; internal set; }

    /// <summary>Section Z coordinate of the gathered data.</summary>
    public int Cz { get; internal set; }

    /// <summary>True after <see cref="SectionMesher.Gather"/> filled the snapshot with cells; false when the section was outside the layout or after <see cref="Reset"/>.</summary>
    public bool HasData { get; internal set; }

    /// <summary>Free slot for callers (for example the section version the snapshot was taken at). Not used by the mesher.</summary>
    public int Version { get; set; }

    /// <summary>A block game never writes a fill, and so never pays for clearing them.</summary>
    internal void SetFill(int index, byte fill)
    {
        Fill[index] = fill;
        _hasFill = true;
    }

    /// <summary>For a world with smooth materials. The caller writes all cells and sets <see cref="HasSmooth"/>.</summary>
    internal SmoothCell[] UseSmooth() => Smooth ??= new SmoothCell[SmoothCount];

    /// <summary>Place of a cell in <see cref="Smooth"/>: x and z from -1 to 16, y from -2 to 17.</summary>
    internal static int SmoothIndex(int x, int y, int z) => x + 1 + ((y + SmoothLand.ReachY) * SmoothStepY) + ((z + 1) * SmoothStepZ);

    /// <summary>The same for a place in the other arrays.</summary>
    internal static int ToSmooth(int index) => index + Dim + (index / (Dim * Dim) * (SmoothStepZ - (Dim * Dim)));

    /// <summary>
    /// The cell is full, but its upper edges may be lower than 1 m, because the land above it is open or low. So it does not hide the sides
    /// of the cells beside it. Not for the two outermost layers.
    /// </summary>
    internal static bool MayBeLower(ReadOnlySpan<SmoothCell> cells, int at)
    {
        SmoothCell cell = cells[at];
        if (!cell.IsSmooth || cell.Height < SmoothLand.Unit)
        {
            return false;
        }

        SmoothCell above = cells[at + SmoothStepY];
        return above.IsOpen || (above.IsSmooth && above.Height < SmoothLand.Unit);
    }

    /// <summary>True if a cell with this look hides what is behind it.</summary>
    internal static bool Hides(VoxelRenderMode mode, byte fill) =>
        mode == VoxelRenderMode.Opaque || (mode == VoxelRenderMode.Surface && fill == 0);

    /// <summary>Starts a snapshot whose arrays somebody else fills. Only the fills are cleared.</summary>
    internal void Begin(int cx, int sy, int cz)
    {
        Cx = cx;
        Sy = sy;
        Cz = cz;
        HasData = true;
        ClearSurface();
    }

    /// <summary>Clears the snapshot to empty cells and zeroes the coordinates and <see cref="Version"/>.</summary>
    public void Reset()
    {
        Array.Clear(Appearance);
        Array.Clear(Opaque);
        Array.Clear(Light);
        if (Smooth is not null)
        {
            Array.Clear(Smooth);
        }

        ClearSurface();
        Cx = 0;
        Sy = 0;
        Cz = 0;
        Version = 0;
        HasData = false;
    }

    private void ClearSurface()
    {
        HasSurface = HasSmooth = false;
        if (_hasFill)
        {
            Array.Clear(Fill);
            _hasFill = false;
        }
    }
}
