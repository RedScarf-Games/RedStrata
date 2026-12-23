using System;
using RedStrata.Core.Diagnostics;
using RedStrata.Lighting;
using RedStrata.Meshing;

namespace RedStrata.View;

/// <summary>Settings of a <see cref="WorldView"/>.</summary>
public sealed record WorldViewOptions
{
    /// <summary>Largest allowed <see cref="UnloadMargin"/>.</summary>
    internal const int MaxUnloadMargin = 16;

    /// <summary>
    /// Chunks beyond <see cref="ColumnStreamer.Radius"/> before a section is dropped, 0 to 16. Out there it is kept as long as
    /// it can be kept up to date, but never built for the first time.
    /// </summary>
    public int UnloadMargin { get; init; } = 2;

    /// <summary>
    /// Time per update on the calling thread for requesting and dropping columns and for their light, in milliseconds. The light
    /// is what joins the columns that workers have solved, and edits. The workers' own time does not count.
    /// </summary>
    public double LightMs { get; init; } = 3;

    /// <summary>
    /// Time per update for finding out which sections have something to draw and for handing them to workers, in milliseconds.
    /// It covers at least one column and one section.
    /// </summary>
    public double GatherMs { get; init; } = 2;

    /// <summary>
    /// Time per update for uploads, in milliseconds. At least one section is uploaded. The sections that one edit changes appear in the same
    /// frame, whatever that takes, up to 256 of them: about 0.02 ms each on a PC.
    /// </summary>
    public double UploadMs { get; init; } = 3;

    /// <summary>
    /// Time for one whole update, in milliseconds. It cuts the other limits short. Every kind of work still does one item, so
    /// that nothing waits forever; no item is large. Choose it by what a frame of the game has left: a phone needs less, such as 4.
    /// </summary>
    public double FrameMs { get; init; } = 8;

    /// <summary>
    /// Makes the meshers for cells whose look has the mode <see cref="VoxelRenderMode.Surface"/>, such as
    /// <see cref="World.MaterialFlags.Layered"/> land. Called on workers, once for each mesh job context. Null: <see cref="SteppedMesher"/>,
    /// which also draws <see cref="World.MaterialFlags.Smooth"/> land.
    /// </summary>
    public Func<ISurfaceMesher>? SurfaceMesher { get; init; }

    /// <summary>Gets failed mesh jobs.</summary>
    public Logger? Logger { get; init; }
}
