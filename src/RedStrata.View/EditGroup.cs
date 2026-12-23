using System.Collections.Generic;

namespace RedStrata.View;

/// <summary>
/// Sections that edits have changed together. All are read in one update, so their meshes fit each other, and all are shown in one update,
/// so there is never a gap where one mesh is new and the next one old. Pooled.
/// </summary>
internal sealed class EditGroup
{
    /// <summary>Without a job there is nothing to draw in the section any more.</summary>
    public List<(SectionPos At, long Version, BuildJob? Job)> Members { get; } = new();

    public bool IsDone
    {
        get
        {
            foreach ((_, _, BuildJob? job) in Members)
            {
                if (job?.Handle is { IsCompleted: false })
                {
                    return false;
                }
            }

            return true;
        }
    }
}
