using System;
using System.IO;
using RedStrata.Hosting;
using RedStrata.Storage;

namespace RedStrata.Gameplay;

/// <summary>Why a save cannot be opened.</summary>
public enum WorldOpenError
{
    /// <summary>Another program, or another world of this one, has the save open.</summary>
    InUse,

    /// <summary>Files that the whole save depends on are damaged. A damaged region or player does not prevent opening.</summary>
    Damaged,

    /// <summary>
    /// The save was made with another seed, generator, generator version or layout. A save of format 1 also with other codecs.
    /// </summary>
    Incompatible,

    /// <summary>The storage refuses: no access, no space, a missing drive.</summary>
    Unavailable,

    /// <summary>A newer version of the engine or of the game made the save. Nothing in it was changed.</summary>
    Newer,
}

/// <summary>A save cannot be opened. <see cref="Exception.InnerException"/> holds the cause.</summary>
public sealed class WorldOpenException : Exception
{
    /// <summary>Creates the exception.</summary>
    public WorldOpenException(WorldOpenError reason, string message, Exception? innerException = null) : base(message, innerException)
    {
        Reason = reason;
    }

    /// <summary>Why the save cannot be opened.</summary>
    public WorldOpenError Reason { get; }

    /// <summary>The exception for an error of the storage, or null for one that has another cause, such as a wrong argument.</summary>
    internal static WorldOpenException? From(Exception error) => error switch
    {
        WorldLockedException => IsHeldByAnother(error.InnerException)
            ? new(WorldOpenError.InUse, "The save is already open.", error)
            : new(WorldOpenError.Unavailable, "The save cannot be locked.", error),
        WorldMismatchException => new(WorldOpenError.Incompatible, error.Message, error),
        StorageVersionException => new(WorldOpenError.Newer, error.Message, error),
        StorageCorruptException => new(WorldOpenError.Damaged, "The save is damaged: " + error.Message, error),
        IOException or UnauthorizedAccessException => new(WorldOpenError.Unavailable, "The save cannot be read or written: " + error.Message, error),
        _ => null,
    };

    /// <summary>
    /// Tells a lock file held by somebody from one that cannot be made. The low half of the code is ERROR_SHARING_VIOLATION
    /// or ERROR_LOCK_VIOLATION on Windows and EWOULDBLOCK on Linux and Android, or on macOS.
    /// </summary>
    private static bool IsHeldByAnother(Exception? cause) => cause is IOException && (cause.HResult & 0xFFFF) is 32 or 33 or 11 or 35;
}
