using System;
using System.Collections.Generic;
using RedStrata.Core.IO;

namespace RedStrata.Content.Packs;

/// <summary>Pack backed by a directory on an <see cref="IFileSystem"/>.</summary>
public sealed class DirectoryPackSource : IPackSource
{
    private readonly IFileSystem _fs;
    private readonly string _root;
    private readonly string _prefix;

    /// <summary>Creates a source rooted at <paramref name="rootDirectory"/>.</summary>
    public DirectoryPackSource(IFileSystem fileSystem, string rootDirectory)
    {
        _fs = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        ArgumentException.ThrowIfNullOrEmpty(rootDirectory);
        _root = rootDirectory.Replace('\\', '/').TrimEnd('/');
        _prefix = _root + "/";
    }

    /// <inheritdoc />
    public IReadOnlyList<string> ListFiles()
    {
        var result = new List<string>();
        foreach (string full in _fs.EnumerateFiles(_root, "*", recursive: true))
        {
            string normalized = full.Replace('\\', '/');
            if (!normalized.StartsWith(_prefix, StringComparison.Ordinal)) continue;
            result.Add(normalized.Substring(_prefix.Length));
        }
        result.Sort(StringComparer.Ordinal);
        return result;
    }

    /// <inheritdoc />
    public bool Exists(string relativePath) => _fs.FileExists(_prefix + relativePath);

    /// <inheritdoc />
    public long Length(string relativePath) => _fs.GetLength(_prefix + relativePath);

    /// <inheritdoc />
    public byte[] ReadFile(string relativePath) => _fs.ReadAllBytes(_prefix + relativePath);
}
