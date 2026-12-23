using System;

namespace RedStrata.Storage;

/// <summary>Thrown when persisted bytes fail validation (magic, version, CRC, length, hash or ordering).</summary>
public sealed class StorageCorruptException : Exception
{
    /// <summary>Creates the exception with a message.</summary>
    public StorageCorruptException(string message) : base(message) { }

    /// <summary>Creates the exception with a message and an inner cause.</summary>
    public StorageCorruptException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>Thrown when a newer version of the engine wrote the data. The data is intact, and nothing was changed.</summary>
public sealed class StorageVersionException : Exception
{
    /// <summary>Creates the exception with a message.</summary>
    public StorageVersionException(string message) : base(message) { }
}

/// <summary>Thrown when a world directory is already open by another owner.</summary>
public sealed class WorldLockedException : Exception
{
    /// <summary>Creates the exception for the given lock file.</summary>
    public WorldLockedException(string lockFilePath, Exception inner)
        : base("World is locked by another owner: " + lockFilePath, inner)
    {
        LockFilePath = lockFilePath;
    }

    /// <summary>Full path of the lock file that could not be acquired.</summary>
    public string LockFilePath { get; }
}
