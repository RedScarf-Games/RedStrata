using System;

namespace RedStrata.Hosting;

/// <summary>The stored world was made with another seed, generator, layout or set of saved components than the options ask for.</summary>
public sealed class WorldMismatchException : InvalidOperationException
{
    /// <summary>Creates the exception with a message.</summary>
    public WorldMismatchException(string message) : base(message) { }
}
