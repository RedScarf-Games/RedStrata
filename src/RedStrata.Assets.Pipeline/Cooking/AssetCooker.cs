using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using RedStrata.Assets;
using RedStrata.Core.IO;
using RedStrata.Core.Jobs;
using RedStrata.Core.Serialization;

namespace RedStrata.Assets.Pipeline.Cooking;

/// <summary>
/// Cooks a loose source tree into processed asset payloads for one platform profile.
/// Output is byte-identical for identical inputs. Results are cached per asset in a <c>.rscache</c> file
/// keyed by the source hash, processor identity, settings, platform and the current hashes of every
/// dependency the processor read.
/// </summary>
public sealed class AssetCooker
{
    /// <summary>File extension of incremental cache entries.</summary>
    public const string CacheExtension = ".rscache";

    private const uint CacheMagic = 0x43435352; // "RSCC" as little-endian bytes
    private const uint CacheFormatVersion = 1;
    private const uint MaxCacheDependencies = 1 << 20;
    private const int MaxCacheStringBytes = 4096;
    private const uint MaxCachePayloadBytes = 1 << 30;

    private readonly ProcessorRegistry _registry;
    private readonly PlatformProfile _platform;
    private readonly JobScheduler _jobs;
    private readonly string? _cacheDir;

    /// <param name="registry">Processors used to cook each file type.</param>
    /// <param name="platform">Target platform profile.</param>
    /// <param name="jobs">Scheduler used for parallel cooking.</param>
    /// <param name="cacheDir">Directory for incremental cache entries, or null to disable caching.</param>
    public AssetCooker(ProcessorRegistry registry, PlatformProfile platform, JobScheduler jobs, string? cacheDir)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _cacheDir = cacheDir is null ? null : Path.GetFullPath(cacheDir);
    }

    /// <summary>The platform profile this cooker targets.</summary>
    public PlatformProfile Platform => _platform;
    /// <summary>Processor registry used to decide which files are cookable.</summary>
    public ProcessorRegistry Registry => _registry;

    /// <summary>
    /// Cooks <paramref name="sourceRoot"/> and writes the cooked assets to the pak at <paramref name="pakPath"/>,
    /// creating its directory and replacing an existing file.
    /// </summary>
    /// <param name="sourceRoot">Directory with the loose sources.</param>
    /// <param name="pakPath">Pak file to write.</param>
    /// <param name="writeOnErrors">
    /// When false, no pak is written if any asset failed. When true, a pak with the assets that succeeded is written.
    /// </param>
    /// <param name="files">File system the pak is written to; the physical one by default. Sources are always read from disk.</param>
    public CookReport CookToPak(string sourceRoot, string pakPath, bool writeOnErrors = false, IFileSystem? files = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(pakPath);
        CookReport report = Cook(sourceRoot);
        if (report.Failed > 0 && !writeOnErrors)
        {
            return report;
        }

        var inputs = new List<PakInput>(report.Assets.Count);
        foreach (CookedAsset asset in report.Assets)
        {
            inputs.Add(new PakInput(asset.Path, asset.FourCC, asset.Compression, asset.Data, asset.DependencyIds));
        }

        RsPakWriter.Write(files ?? new PhysicalFileSystem(), Path.GetFullPath(pakPath), inputs);
        return report;
    }

    /// <summary>
    /// Cooks every file under <paramref name="sourceRoot"/> that has a registered processor. Files are
    /// visited in ordinal order of their relative paths, so the report is stable regardless of scheduling.
    /// </summary>
    public CookReport Cook(string sourceRoot)
    {
        ArgumentNullException.ThrowIfNull(sourceRoot);
        string root = Path.GetFullPath(sourceRoot);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"source directory not found: {root}");
        }

        var stopwatch = Stopwatch.StartNew();
        List<string> paths = EnumerateSources(root);
        var results = new CookedAsset?[paths.Count];
        var errors = new CookError?[paths.Count];

        if (paths.Count > 0)
        {
            _jobs.ParallelFor(paths.Count, i =>
            {
                string rel = paths[i];
                try
                {
                    results[i] = CookCore(root, rel);
                }
                catch (Exception ex)
                {
                    errors[i] = new CookError(rel, Describe(ex));
                }
            });
        }

        var assets = new List<CookedAsset>(paths.Count);
        var failures = new List<CookError>();
        for (int i = 0; i < paths.Count; i++)
        {
            if (results[i] is { } asset)
            {
                assets.Add(asset);
            }
            else if (errors[i] is { } error)
            {
                failures.Add(error);
            }
        }

        stopwatch.Stop();
        return new CookReport(assets, failures, stopwatch.Elapsed);
    }

    /// <summary>Cooks one file. Used by <c>DevAssetSource</c> for on-demand cooking.</summary>
    /// <exception cref="AssetProcessException">No processor, unreadable source, or processor failure.</exception>
    public CookedAsset CookFile(string sourceRoot, string relativePath)
    {
        ArgumentNullException.ThrowIfNull(sourceRoot);
        string root = Path.GetFullPath(sourceRoot);
        return CookCore(root, ProcessContext.NormalizeRelative(relativePath));
    }

    private CookedAsset CookCore(string root, string rel)
    {
        IAssetProcessor processor = _registry.Find(rel)
            ?? throw new AssetProcessException(rel, "no processor registered for this file type");

        byte[] source = File.ReadAllBytes(ProcessContext.ResolveInside(root, rel));
        ulong sourceHash = XxHash64.Compute(source);
        string? cachePath = _cacheDir is null ? null : Path.Combine(_cacheDir, ToNative(rel) + CacheExtension);

        if (cachePath is not null)
        {
            CookedAsset? cached = TryLoadCache(cachePath, root, rel, sourceHash, processor);
            if (cached is not null)
            {
                return cached;
            }
        }

        var context = new ProcessContext(root, rel, source, _platform);
        byte[] data = processor.Process(context);
        DependencyRecord[] deps = new DependencyRecord[context.Dependencies.Count];
        for (int i = 0; i < deps.Length; i++)
        {
            deps[i] = context.Dependencies[i];
        }

        var asset = new CookedAsset(rel, processor.FourCC, _platform.Compression, data, deps, cacheHit: false);
        if (cachePath is not null)
        {
            ulong key = ComputeKey(sourceHash, processor, deps);
            WriteCache(cachePath, key, sourceHash, asset);
        }

        return asset;
    }

    private List<string> EnumerateSources(string root)
    {
        var paths = new List<string>();
        foreach (string full in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(root, full).Replace('\\', '/');
            if (IsExcluded(rel))
            {
                continue;
            }

            if (_registry.Find(rel) is null)
            {
                continue;
            }

            paths.Add(rel);
        }

        paths.Sort(StringComparer.Ordinal);
        return paths;
    }

    private static bool IsExcluded(string rel)
    {
        if (rel.EndsWith(CacheExtension, StringComparison.OrdinalIgnoreCase)
            || rel.EndsWith(".rspak", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (string segment in rel.Split('/'))
        {
            if (segment.Equals(".rscache", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Key covers everything that can change the output. Dependency hashes are the current on-disk values.</summary>
    private ulong ComputeKey(ulong sourceHash, IAssetProcessor processor, IReadOnlyList<DependencyRecord> deps)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(CacheFormatVersion);
            w.Write(sourceHash);
            WriteString(w, processor.Id);
            w.Write(processor.Version);
            WriteString(w, processor.Settings);
            WriteString(w, _platform.Name);
            w.Write((byte)_platform.Compression);
            w.Write((uint)deps.Count);
            for (int i = 0; i < deps.Count; i++)
            {
                WriteString(w, deps[i].Path);
                w.Write(deps[i].Hash);
                w.Write(deps[i].Found);
            }
        }

        return XxHash64.Compute(ms.ToArray());
    }

    private CookedAsset? TryLoadCache(string cachePath, string root, string rel, ulong sourceHash, IAssetProcessor processor)
    {
        if (!File.Exists(cachePath))
        {
            return null;
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(cachePath);
            using var ms = new MemoryStream(bytes, writable: false);
            using var r = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);

            if (r.ReadUInt32() != CacheMagic || r.ReadUInt32() != CacheFormatVersion)
            {
                return null;
            }

            ulong storedKey = r.ReadUInt64();
            if (r.ReadUInt64() != sourceHash)
            {
                return null;
            }

            uint fourCC = r.ReadUInt32();
            byte compression = r.ReadByte();
            if (fourCC != processor.FourCC || compression > (byte)PakCompression.Brotli)
            {
                return null;
            }

            uint depCount = r.ReadUInt32();
            if (depCount > MaxCacheDependencies || depCount > ms.Length - ms.Position)
            {
                return null;
            }

            var probed = new DependencyRecord[depCount];
            for (int i = 0; i < probed.Length; i++)
            {
                string depPath = ReadString(r);
                _ = r.ReadUInt64();
                _ = r.ReadBoolean();
                probed[i] = ProcessContext.Probe(root, depPath);
            }

            uint dataLength = r.ReadUInt32();
            if (dataLength > MaxCachePayloadBytes || dataLength > ms.Length - ms.Position)
            {
                return null;
            }

            byte[] data = r.ReadBytes((int)dataLength);
            if (ms.Position != ms.Length)
            {
                return null;
            }

            if (ComputeKey(sourceHash, processor, probed) != storedKey)
            {
                return null;
            }

            return new CookedAsset(rel, fourCC, (PakCompression)compression, data, probed, cacheHit: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                   or EndOfStreamException or ArgumentException or AssetProcessException)
        {
            // A corrupt or stale cache entry is only a miss; the asset is cooked again.
            return null;
        }
    }

    private void WriteCache(string cachePath, ulong key, ulong sourceHash, CookedAsset asset)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(CacheMagic);
            w.Write(CacheFormatVersion);
            w.Write(key);
            w.Write(sourceHash);
            w.Write(asset.FourCC);
            w.Write((byte)asset.Compression);
            w.Write((uint)asset.Dependencies.Count);
            for (int i = 0; i < asset.Dependencies.Count; i++)
            {
                DependencyRecord dep = asset.Dependencies[i];
                WriteString(w, dep.Path);
                w.Write(dep.Hash);
                w.Write(dep.Found);
            }

            w.Write((uint)asset.Data.Length);
            w.Write(asset.Data);
        }

        string? dir = Path.GetDirectoryName(cachePath);
        if (dir is not null)
        {
            Directory.CreateDirectory(dir);
        }

        // Cache writes are best effort: a failure leaves no entry and the next cook recomputes.
        string temp = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, ms.ToArray());
            File.Move(temp, cachePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void WriteString(BinaryWriter w, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        w.Write((uint)bytes.Length);
        w.Write(bytes);
    }

    private static string ReadString(BinaryReader r)
    {
        uint length = r.ReadUInt32();
        if (length > MaxCacheStringBytes || length > r.BaseStream.Length - r.BaseStream.Position)
        {
            throw new InvalidDataException("cache string length out of range");
        }

        byte[] bytes = r.ReadBytes((int)length);
        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
    }

    private static string ToNative(string rel) =>
        rel.Replace('/', Path.DirectorySeparatorChar);

    private static string Describe(Exception ex) =>
        ex is AssetProcessException processException
            ? processException.Message
            : ex.GetType().Name + ": " + ex.Message;
}
