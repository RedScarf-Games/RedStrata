using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using Android.Content.Res;
using Android.Runtime;
using RedStrata.Core.IO;

namespace RedStrata.Platform.Android;

/// <summary>
/// The assets of the APK, read-only, with the path rules of <see cref="ReadOnlyFolder"/>. A file that is stored uncompressed is read and mapped
/// without a copy.
/// </summary>
public sealed unsafe class AndroidAssetFileSystem : IFileSystem
{
    private const int ModeBuffer = 3;

    private readonly AssetManager _java;
    private readonly nint _manager;
    private readonly DateTime _installed;

    public AndroidAssetFileSystem(AssetManager assets, DateTime installedUtc)
    {
        ArgumentNullException.ThrowIfNull(assets);
        _java = assets;
        _manager = Native.AAssetManager_fromJava(JNIEnv.Handle, assets.Handle);
        _installed = installedUtc;
    }

    public bool FileExists(string path)
    {
        Check(path);
        nint asset = path.Length == 0 ? 0 : Native.AAssetManager_open(_manager, path, ModeBuffer);
        if (asset == 0)
        {
            return false;
        }

        Native.AAsset_close(asset);
        return true;
    }

    public bool DirectoryExists(string path)
    {
        Check(path);
        return path.Length == 0 || _java.List(path) is { Length: > 0 };
    }

    public Stream OpenRead(string path) => new AssetStream(new View(Open(path), path));

    public byte[] ReadAllBytes(string path)
    {
        using var view = new View(Open(path), path);
        return view.Span(0, checked((int)view.Length)).ToArray();
    }

    public long GetLength(string path)
    {
        nint asset = Open(path);
        long length = Native.AAsset_getLength64(asset);
        Native.AAsset_close(asset);
        return length;
    }

    public DateTime GetLastWriteTimeUtc(string path)
    {
        Check(path);
        return _installed;
    }

    public IReadOnlyFileView Map(string path) => new View(Open(path), path);

    /// <inheritdoc/>
    public IEnumerable<string> EnumerateFiles(string directory, string pattern = "*", bool recursive = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(pattern);
        if (pattern.AsSpan().ContainsAny('/', '\\', ':') || pattern == "..")
        {
            throw new ArgumentException($"'{pattern}' is not a pattern for file names.", nameof(pattern));
        }

        Check(directory);
        var found = new List<string>();
        Collect(directory, pattern, recursive, found);
        return found;
    }

    /// <inheritdoc/>
    public IEnumerable<string> EnumerateDirectories(string directory)
    {
        Check(directory);
        var found = new List<string>();
        foreach (string name in _java.List(directory) ?? [])
        {
            string path = Join(directory, name);
            if (!FileExists(path))
            {
                found.Add(path);
            }
        }

        return found;
    }

    public void CreateDirectory(string path) => throw ReadOnly();

    public void WriteAllBytesAtomic(string path, ReadOnlySpan<byte> data) => throw ReadOnly();

    public void Delete(string path) => throw ReadOnly();

    private void Collect(string directory, string pattern, bool recursive, List<string> found)
    {
        foreach (string name in _java.List(directory) ?? [])
        {
            string path = Join(directory, name);
            if (FileExists(path))
            {
                if (FileSystemName.MatchesSimpleExpression(pattern, name))
                {
                    found.Add(path);
                }
            }
            else if (recursive)
            {
                Collect(path, pattern, recursive, found);
            }
        }
    }

    private static string Join(string directory, string name) => directory.Length == 0 ? name : directory + "/" + name;

    private static NotSupportedException ReadOnly() => new("Assets are read-only.");

    private nint Open(string path)
    {
        Check(path);
        nint asset = path.Length == 0 ? 0 : Native.AAssetManager_open(_manager, path, ModeBuffer);
        return asset != 0 ? asset : throw new FileNotFoundException($"There is no asset '{path}'.", path);
    }

    private static void Check(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        bool valid = !path.AsSpan().ContainsAny('\\', ':', '\0');
        if (path.Length > 0)
        {
            foreach (Range part in path.AsSpan().Split('/'))
            {
                ReadOnlySpan<char> name = path.AsSpan(part);
                valid &= name.Length > 0 && name[^1] is not ('.' or ' ');
            }
        }

        if (!valid)
        {
            throw new ArgumentException($"'{path}' is not a relative path with '/' inside the assets.", nameof(path));
        }
    }

    private sealed class View : IReadOnlyFileView
    {
        private nint _asset;

        public View(nint asset, string path)
        {
            _asset = asset;
            Length = Native.AAsset_getLength64(asset);
            Pointer = (byte*)Native.AAsset_getBuffer(asset);
            if (Pointer == null && Length > 0)
            {
                Dispose();
                throw new IOException($"The asset '{path}' could not be read.");
            }
        }

        public long Length { get; }

        public byte* Pointer { get; private set; }

        public ReadOnlySpan<byte> Span(long offset, int length)
        {
            ObjectDisposedException.ThrowIf(_asset == 0, this);
            if (offset < 0 || length < 0 || offset > Length - length)
            {
                throw new ArgumentOutOfRangeException(nameof(offset));
            }

            return new ReadOnlySpan<byte>(Pointer + offset, length);
        }

        public void Dispose()
        {
            if (_asset != 0)
            {
                Native.AAsset_close(_asset);
                _asset = 0;
                Pointer = null;
            }
        }
    }

    private sealed class AssetStream(View view) : UnmanagedMemoryStream(view.Pointer == null ? (byte*)1 : view.Pointer, view.Length)
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            view.Dispose();
        }
    }
}
