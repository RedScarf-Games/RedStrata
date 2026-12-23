using RedStrata.Core.Mathematics;

namespace RedStrata.Lighting;

/// <summary>What the streamer knows about one chunk column. Pooled.</summary>
internal sealed class StreamColumn
{
    public int Cx, Cz;

    /// <summary>The streamer requested the terrain of this column.</summary>
    public bool HoldsTerrain;

    /// <summary>The streamer requested the light of this column.</summary>
    public bool HoldsLight;

    /// <summary>In the list of columns that wait for their light.</summary>
    public bool Unlit;

    /// <summary>
    /// The light of a neighbour was dropped while this column kept its own, which may come from there. An edit in the neighbour
    /// is then unknown to the solver.
    /// </summary>
    public bool BesideDropped;

    /// <summary>In the list of columns with edits that the light has not finished.</summary>
    public bool LightEdited;
}

/// <summary>The one view of a streamer. Called on the main thread, during a pump or an invalidation.</summary>
internal interface IColumnViewer
{
    /// <summary>Everything in the column may have changed.</summary>
    void ColumnStale(int cx, int cz);

    /// <summary>The light of a section (chunk x, section y, chunk z), or of a cell next to it, changed.</summary>
    void LightChanged(Int3 section);
}
