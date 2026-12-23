using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using RedStrata.Core.IO;

namespace RedStrata.Core.Diagnostics;

/// <summary>
/// Writes a text file about an error that ended the program. It stays on the device; the player decides whether to send it. The home folder of
/// the user is replaced by "~", but log lines are taken as they are.
/// </summary>
public static class CrashReport
{
    public const int MaxBytes = 64 * 1024;

    private const int MaxReports = 5;
    private const int MaxHeaderChars = 1024;

    /// <summary>Part of the file that the error may take, so that some log lines always fit.</summary>
    private const int MaxErrorChars = 40 * 1024;

    /// <summary>
    /// Writes one text file and keeps the newest five. Never throws. Returns the full path, or null when it could not write.
    /// </summary>
    public static string? Write(string directory, string app, string version, string device, Exception error, ReadOnlySpan<string> lastLogLines)
    {
        try
        {
            byte[] text = Format(app, version, device, error, lastLogLines, DateTime.UtcNow);
            var files = new PhysicalFileSystem();
            directory = Path.GetFullPath(directory);
            string path;
            DateTime time = DateTime.UtcNow;
            do
            {
                path = Path.Combine(directory, "crash-" + time.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".txt");
                time = time.AddMilliseconds(1);
            }
            while (files.FileExists(path));

            files.WriteAllBytesAtomic(path, text);
            DeleteOld(files, directory);
            return path;
        }
        catch (Exception)
        {
            return null; // The error that led here matters more.
        }
    }

    internal static byte[] Format(string app, string version, string device, Exception error, ReadOnlySpan<string> lastLogLines, DateTime time)
    {
        var text = new StringBuilder();
        text.Append(Cut($"{app} {version}", MaxHeaderChars)).Append('\n');
        text.Append(time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(" UTC\n");
        text.Append(Cut(device, MaxHeaderChars)).Append('\n');
        text.Append(RuntimeInformation.FrameworkDescription).Append(", ").Append(RuntimeInformation.RuntimeIdentifier).Append("\n\n");
        text.Append(Cut(Describe(error), MaxErrorChars)).Append("\n\nLast log lines:\n");

        // The newest lines are the ones to keep. A character takes at most three bytes per UTF-16 unit.
        int first = lastLogLines.Length;
        int room = MaxBytes - Encoding.UTF8.GetByteCount(text.ToString());
        while (first > 0 && (room -= Encoding.UTF8.GetByteCount(lastLogLines[first - 1] ?? "") + 1) >= 0)
        {
            first--;
        }

        foreach (string line in lastLogLines[first..])
        {
            text.Append(line).Append('\n');
        }

        byte[] bytes = Encoding.UTF8.GetBytes(HideHome(text.ToString()));
        int end = Math.Min(bytes.Length, MaxBytes);
        while (end < bytes.Length && end > 0 && (bytes[end] & 0xC0) == 0x80)
        {
            end--;
        }

        return end == bytes.Length ? bytes : bytes.AsSpan(0, end).ToArray();
    }

    private static string Describe(Exception error)
    {
        try
        {
            return error.ToString();
        }
        catch (Exception)
        {
            return error.GetType().FullName ?? "";
        }
    }

    private static string HideHome(string text)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length > 3 ? text.Replace(home, "~", StringComparison.OrdinalIgnoreCase) : text;
    }

    private static string Cut(string? text, int maxChars) => text is null ? "" : text.Length <= maxChars ? text : text[..maxChars] + "...";

    private static void DeleteOld(PhysicalFileSystem files, string directory)
    {
        // The names sort by time.
        var reports = new List<string>(files.EnumerateFiles(directory, "crash-????????-??????-???.txt"));
        reports.Sort(StringComparer.Ordinal);
        for (int i = 0; i < reports.Count - MaxReports; i++)
        {
            files.Delete(reports[i]);
        }
    }
}
