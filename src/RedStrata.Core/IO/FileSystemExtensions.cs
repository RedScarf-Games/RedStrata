using System;
using System.IO;

namespace RedStrata.Core.IO;

/// <summary>Helpers built on <see cref="IFileSystem"/>.</summary>
public static class FileSystemExtensions
{
    private const int FirstBuffer = 4096;

    /// <summary>
    /// Reads a whole file of at most <paramref name="maxBytes"/> bytes, for settings, markers and other small input. The
    /// limit is applied to the bytes read, so it also holds for a file that grows or whose length is reported wrongly.
    /// False (and an empty array) for a missing, unreadable or longer file.
    /// </summary>
    public static bool TryReadSmall(this IFileSystem files, string path, int maxBytes, out byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentOutOfRangeException.ThrowIfNegative(maxBytes);
        bytes = [];
        // One byte more than allowed tells "exactly full" from "too long".
        int cap = (int)Math.Min((long)maxBytes + 1, Array.MaxLength);
        try
        {
            using Stream stream = files.OpenRead(path);
            var buffer = new byte[Math.Min(cap, FirstBuffer)];
            int length = 0;
            while (true)
            {
                if (length == buffer.Length)
                {
                    if (length == cap) break;
                    Array.Resize(ref buffer, (int)Math.Min(2L * length, cap));
                }
                int read = stream.Read(buffer, length, buffer.Length - length);
                if (read == 0) break;
                length += read;
            }
            if (length > maxBytes) return false;
            bytes = buffer.AsSpan(0, length).ToArray();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
