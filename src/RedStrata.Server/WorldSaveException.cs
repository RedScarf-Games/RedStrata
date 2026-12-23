using System;
using System.Collections.Generic;
using System.IO;

namespace RedStrata.Server;

/// <summary>
/// A save of the server that did not write everything. What is missing stays in memory, and the next save tries it again.
/// <see cref="Exception.Message"/> is for the operator: it may contain file paths, so it does not go to remote clients.
/// </summary>
public sealed class WorldSaveException : IOException
{
    internal WorldSaveException(string message, IReadOnlyList<string> players, bool worldFailed, int unsavedRegions, Exception? cause)
        : base(message, cause)
    {
        Players = players;
        WorldFailed = worldFailed;
        UnsavedRegions = unsavedRegions;
    }

    /// <summary>Names of the players, online or not, whose records were not written. The names were chosen by the players.</summary>
    public IReadOnlyList<string> Players { get; }

    /// <summary>Changes of the world itself were not written.</summary>
    public bool WorldFailed { get; }

    /// <summary>Regions with changes that are not on disk.</summary>
    public int UnsavedRegions { get; }
}
