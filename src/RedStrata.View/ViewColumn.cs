namespace RedStrata.View;

/// <summary>What the view knows about one chunk column. Pooled.</summary>
internal sealed class ViewColumn(int sections)
{
    public int Cx, Cz;

    /// <summary>Results of the readiness checks, valid during the update with this number.</summary>
    public long ReadyUpdate, BuildableUpdate;
    public bool Ready, Buildable;

    /// <summary>Sections whose shown mesh is missing or out of date.</summary>
    public int Stale;

    /// <summary>
    /// A stale section may be neither queued nor with a worker. While there is a long queue, this keeps the view from looking at
    /// all its sections in every update.
    /// </summary>
    public bool Unlisted;

    /// <summary>Sections that have a mesh.</summary>
    public int Resident;

    public readonly SectionState[] Sections = new SectionState[sections];
}

/// <summary>
/// Versions are unique within a view, so a job result can never be taken for that of a later section at the same place.
/// </summary>
internal struct SectionState
{
    /// <summary>Changes whenever the content may have changed.</summary>
    public long Version;

    /// <summary>Version of the shown mesh; 0 if there is none.</summary>
    public long Shown;

    /// <summary>Version a worker is building; 0 if none.</summary>
    public long Building;

    /// <summary>
    /// Time of the first edit that no gathered mesh has; 0 if there is none. The sections that an edit has touched must change on the screen in
    /// the same frame, see <see cref="EditGroup"/>.
    /// </summary>
    public long EditedAt;

    /// <summary>The neighbours that these edits have touched too, one bit each: x + 3 z + 9 y, counted from -1.</summary>
    public uint Links;

    /// <summary>Belongs to the group that is just being collected.</summary>
    public bool Collected;

    /// <summary>Time of the next attempt after a failure.</summary>
    public long RetryAt;

    public byte Failures;

    /// <summary>Results in a row that were out of date when they arrived.</summary>
    public byte Outdated;

    /// <summary>In the list of pending sections.</summary>
    public bool Queued;
}
