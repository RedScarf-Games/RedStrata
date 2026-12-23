using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace RedStrata.Core.Diagnostics;

/// <summary>
/// Appends log lines to a file of bounded size. When the next line would not fit, the file is renamed to
/// <c>&lt;path&gt;.old</c> (replacing the previous one) and a new file is started. Thread-safe and best effort: it never
/// throws, and a line that cannot be written is lost. Combine it with the console through <see cref="FanOutLogSink"/>.
/// </summary>
/// <remarks>
/// Uses <see cref="System.IO"/> directly because <c>IFileSystem</c> cannot append; consoles supply their own sink.
/// </remarks>
public sealed class FileLogSink : ILogSink
{
    private readonly object _gate = new();
    private readonly string? _path; // null: the path is unusable, nothing is written
    private readonly LogLevel _minimum;
    private readonly long _maxBytes;

    public FileLogSink(string path, LogLevel minimum = LogLevel.Warning, long maxBytes = 1 << 20)
    {
        _minimum = minimum;
        _maxBytes = maxBytes;
        try
        {
            _path = Path.GetFullPath(path);
        }
        catch (Exception)
        {
            _path = null;
        }
    }

    public void Write(LogLevel level, string category, string message, Exception? error)
    {
        if (_path is null || level < _minimum || _maxBytes <= 0) return;
        try
        {
            byte[] line = Format(level, category, message, error);
            lock (_gate)
            {
                Append(_path, line);
            }
        }
        catch (Exception)
        {
            // A logger must not take the game down, and it has nowhere to report its own failure.
        }
    }

    private void Append(string path, byte[] line)
    {
        string? directory = Path.GetDirectoryName(path);
        if (directory is not null) Directory.CreateDirectory(directory);

        var file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        try
        {
            if (file.Length > 0 && file.Length + line.Length > _maxBytes)
            {
                file.Dispose();
                // If the rename fails, the line is dropped and the file does not grow.
                File.Move(path, path + ".old", overwrite: true);
                file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            }
            file.Write(line);
        }
        finally
        {
            file.Dispose();
        }
    }

    /// <summary>One entry as UTF-8, cut to the size limit at a character boundary.</summary>
    private byte[] Format(LogLevel level, string category, string message, Exception? error)
    {
        // A character takes at least one byte, so nothing past this many characters can be written.
        int maxChars = (int)Math.Min(_maxBytes, int.MaxValue / 8);
        var text = new StringBuilder();
        text.Append(DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
        text.Append(' ').Append(level).Append(" [");
        AppendCut(text, category, maxChars);
        text.Append("] ");
        AppendCut(text, message, maxChars);
        text.Append('\n');
        if (error is not null)
        {
            AppendCut(text, error.ToString(), maxChars);
            text.Append('\n');
        }

        byte[] bytes = Encoding.UTF8.GetBytes(text.ToString());
        if (bytes.Length <= _maxBytes) return bytes;

        int end = (int)_maxBytes - 1;
        while (end > 0 && (bytes[end] & 0xC0) == 0x80) end--;
        bytes[end] = (byte)'\n';
        return bytes.AsSpan(0, end + 1).ToArray();
    }

    private static void AppendCut(StringBuilder text, string? value, int maxChars)
    {
        if (value is not null) text.Append(value, 0, Math.Min(value.Length, maxChars));
    }
}
