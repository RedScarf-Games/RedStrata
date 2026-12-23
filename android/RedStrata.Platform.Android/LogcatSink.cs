using System;
using RedStrata.Core.Diagnostics;
using AndroidLog = Android.Util.Log;
using LogPriority = Android.Util.LogPriority;

namespace RedStrata.Platform.Android;

/// <summary>Writes to logcat under the tag "RedStrata".</summary>
public sealed class LogcatSink : ILogSink
{
    private const string Tag = "RedStrata";

    public void Write(LogLevel level, string category, string message, Exception? error)
    {
        LogPriority priority = level switch
        {
            LogLevel.Trace => LogPriority.Verbose,
            LogLevel.Debug => LogPriority.Debug,
            LogLevel.Info => LogPriority.Info,
            LogLevel.Warning => LogPriority.Warn,
            _ => LogPriority.Error,
        };
        AndroidLog.WriteLine(priority, Tag, error is null ? $"[{category}] {message}" : $"[{category}] {message}\n{error}");
    }
}
