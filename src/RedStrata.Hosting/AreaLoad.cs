namespace RedStrata.Hosting;

/// <summary>Result of <see cref="HostedWorld.EnsureAreaLoaded"/>.</summary>
public enum AreaLoad
{
    /// <summary>The whole area is in memory.</summary>
    Loaded,

    /// <summary>A region of it is damaged. It shows generated land and takes no edits, now and in every later call.</summary>
    Damaged,

    /// <summary>A region of it cannot be read right now. A later call can work.</summary>
    NotReadable,
}
