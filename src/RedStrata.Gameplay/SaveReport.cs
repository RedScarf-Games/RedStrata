namespace RedStrata.Gameplay;

/// <summary>Result of <see cref="GameWorld.Save"/>.</summary>
/// <param name="Written">Regions written by this save.</param>
/// <param name="Unsaved">Regions with changes that are still only in memory. Damaged regions are not counted.</param>
/// <param name="Error">What went wrong, or null.</param>
public readonly record struct SaveReport(int Written, int Unsaved, string? Error)
{
    /// <summary>True when there was no error and no region was left unsaved.</summary>
    public bool Ok => Error is null && Unsaved == 0;
}
