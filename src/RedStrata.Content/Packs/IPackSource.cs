using System.Collections.Generic;

namespace RedStrata.Content.Packs;

/// <summary>Read-only view of the files that make up one content pack.</summary>
/// <remarks>Paths are relative to the pack root, use '/' separators and never start with '/'.</remarks>
public interface IPackSource
{
    /// <summary>Returns every file in the pack, sorted ordinally.</summary>
    IReadOnlyList<string> ListFiles();

    /// <summary>Returns true when <paramref name="relativePath"/> exists in the pack.</summary>
    bool Exists(string relativePath);

    /// <summary>Returns the byte length of a file without reading it.</summary>
    long Length(string relativePath);

    /// <summary>Reads a whole file. Callers must check <see cref="Length"/> against their limits first.</summary>
    byte[] ReadFile(string relativePath);
}
