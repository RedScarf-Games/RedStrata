using System;
using System.IO;

namespace RedStrata.Storage;

/// <summary>Exclusive ownership of a world directory for the lifetime of the object.</summary>
public interface IWorldLock : IDisposable
{
}

/// <summary>World lock backed by an open <see cref="FileStream"/> with <see cref="FileShare.None"/>.</summary>
public sealed class FileWorldLock : IWorldLock
{
    private FileStream? _stream;

    private FileWorldLock(FileStream stream) => _stream = stream;

    /// <summary>Acquires the lock file, throwing <see cref="WorldLockedException"/> when another handle holds it.</summary>
    public static FileWorldLock Acquire(string path)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException e)
        {
            throw new WorldLockedException(path, e);
        }
        catch (UnauthorizedAccessException e)
        {
            throw new WorldLockedException(path, e);
        }

        return new FileWorldLock(stream);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        FileStream? stream = _stream;
        _stream = null;
        stream?.Dispose();
    }
}
