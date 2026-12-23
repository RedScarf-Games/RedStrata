using System;
using System.Collections.Generic;
using System.IO;
using RedStrata.Assets;
using RedStrata.Core.Serialization;

namespace RedStrata.Assets.Pipeline.Cooking;

/// <summary>A file a processor looked at. Hash is 0 when the file was absent (absence is also a dependency).</summary>
public readonly record struct DependencyRecord(string Path, ulong Hash, bool Found);

/// <summary>Per-asset processing state: source bytes, dependency reads and the target platform.</summary>
public sealed class ProcessContext
{
    private readonly List<DependencyRecord> _dependencies = new();

    public ProcessContext(string sourceRoot, string relativePath, byte[] source, PlatformProfile platform)
    {
        SourceRoot = sourceRoot;
        RelativePath = relativePath;
        Source = source;
        Platform = platform;
    }

    /// <summary>Absolute source root directory.</summary>
    public string SourceRoot { get; }

    /// <summary>Source-relative path of the asset being cooked, with forward slashes.</summary>
    public string RelativePath { get; }

    /// <summary>Raw bytes of the source file.</summary>
    public byte[] Source { get; }

    public PlatformProfile Platform { get; }

    /// <summary>Every file probed or read so far, in first-access order.</summary>
    public IReadOnlyList<DependencyRecord> Dependencies => _dependencies;

    /// <summary>Reads a file relative to the source root. Missing files are recorded and return false.</summary>
    public bool TryReadDependency(string relativePath, out byte[]? data)
    {
        string rel = NormalizeRelative(relativePath);
        string full = ResolveInside(SourceRoot, rel);
        if (File.Exists(full))
        {
            data = File.ReadAllBytes(full);
            Record(new DependencyRecord(rel, XxHash64.Compute(data), true));
            return true;
        }

        data = null;
        Record(new DependencyRecord(rel, 0, false));
        return false;
    }

    /// <summary>Reads a required dependency or throws.</summary>
    public byte[] ReadDependency(string relativePath)
    {
        if (TryReadDependency(relativePath, out byte[]? data))
        {
            return data!;
        }

        throw new AssetProcessException(RelativePath, $"missing dependency '{relativePath}'");
    }

    internal static DependencyRecord Probe(string sourceRoot, string rel)
    {
        string full = ResolveInside(sourceRoot, rel);
        if (!File.Exists(full))
        {
            return new DependencyRecord(rel, 0, false);
        }

        return new DependencyRecord(rel, XxHash64.Compute(File.ReadAllBytes(full)), true);
    }

    private void Record(DependencyRecord record)
    {
        for (int i = 0; i < _dependencies.Count; i++)
        {
            if (_dependencies[i].Path == record.Path)
            {
                _dependencies[i] = record;
                return;
            }
        }

        _dependencies.Add(record);
    }

    /// <summary>
    /// Full path of a source-relative path. Throws when the file would be outside the root, also when it is reached
    /// through a link: source trees can come from strangers. The root itself may be a link.
    /// </summary>
    internal static string ResolveInside(string sourceRoot, string rel)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceRoot));
        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            throw new AssetProcessException(rel, "path is not usable", ex);
        }

        string prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (full.Length <= prefix.Length || !full.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new AssetProcessException(rel, "path escapes the source root");
        }

        for (string current = full; current.Length > prefix.Length; current = Path.GetDirectoryName(current)!)
        {
            if (IsLink(current))
            {
                throw new AssetProcessException(rel, "path leads through a link");
            }
        }

        return full;
    }

    private static bool IsLink(string path)
    {
        try
        {
            // Other reparse points, such as the placeholders of cloud storage, have no link target.
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 && new FileInfo(path).LinkTarget is not null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// Normalises separators and resolves "." and ".." segments. Paths may not escape the root and may not contain a
    /// colon, which starts a drive or a file stream on Windows.
    /// </summary>
    public static string NormalizeRelative(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Contains(':'))
        {
            throw new AssetProcessException(path, "path must be relative and without ':'");
        }

        var parts = new List<string>();
        foreach (string part in path.Replace('\\', '/').Split('/'))
        {
            if (part.Length == 0 || part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                if (parts.Count == 0)
                {
                    throw new AssetProcessException(path, "path escapes the source root");
                }

                parts.RemoveAt(parts.Count - 1);
                continue;
            }

            parts.Add(part);
        }

        if (parts.Count == 0)
        {
            throw new AssetProcessException(path, "empty asset path");
        }

        return string.Join('/', parts);
    }

    /// <summary>Resolves a reference found in a file relative to that file's directory. Leading '/' means root-relative.</summary>
    public static string ResolveRelative(string fromRelativeFile, string target)
    {
        string t = target.Replace('\\', '/');
        if (t.StartsWith('/'))
        {
            return NormalizeRelative(t);
        }

        int slash = fromRelativeFile.LastIndexOf('/');
        string dir = slash < 0 ? string.Empty : fromRelativeFile[..slash];
        return NormalizeRelative(dir.Length == 0 ? t : dir + "/" + t);
    }
}
