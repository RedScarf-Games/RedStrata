using System;
using System.IO;

namespace RedStrata.Core.Diagnostics;

public enum LogLevel
{
    Trace,
    Debug,
    Info,
    Warning,
    Error,
}

/// <summary>Destination for log lines (console, file, MCP buffer, platform log).</summary>
public interface ILogSink
{
    void Write(LogLevel level, string category, string message, Exception? error);
}

/// <summary>Writes to stderr, keeping stdout free for protocols such as MCP over stdio.</summary>
public sealed class ConsoleLogSink : ILogSink
{
    private readonly object _gate = new();
    private readonly TextWriter _out;

    public ConsoleLogSink(TextWriter? output = null) => _out = output ?? Console.Error;

    public void Write(LogLevel level, string category, string message, Exception? error)
    {
        lock (_gate)
        {
            _out.WriteLine($"{DateTime.UtcNow:HH:mm:ss.fff} {Short(level)} [{category}] {message}");
            if (error is not null) _out.WriteLine(error);
        }
    }

    private static string Short(LogLevel l) => l switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Info => "INF",
        LogLevel.Warning => "WRN",
        _ => "ERR",
    };
}

/// <summary>Keeps the most recent lines in memory, e.g. for the MCP <c>logs.tail</c> tool.</summary>
public sealed class RingLogSink : ILogSink
{
    private readonly string[] _lines;
    private int _next;
    private long _total;
    private readonly object _gate = new();

    public RingLogSink(int capacity = 1024) => _lines = new string[capacity];

    public void Write(LogLevel level, string category, string message, Exception? error)
    {
        string line = $"{DateTime.UtcNow:HH:mm:ss.fff} {level} [{category}] {message}" + (error is null ? "" : $" :: {error.GetType().Name}: {error.Message}");
        lock (_gate)
        {
            _lines[_next] = line;
            _next = (_next + 1) % _lines.Length;
            _total++;
        }
    }

    public string[] Tail(int count)
    {
        lock (_gate)
        {
            int available = (int)Math.Min(_total, _lines.Length);
            count = Math.Min(count, available);
            var result = new string[count];
            for (int i = 0; i < count; i++)
            {
                int idx = (_next - count + i + _lines.Length) % _lines.Length;
                result[i] = _lines[idx];
            }
            return result;
        }
    }
}

/// <summary>Fans a log line out to several sinks.</summary>
public sealed class FanOutLogSink(params ILogSink[] sinks) : ILogSink
{
    public void Write(LogLevel level, string category, string message, Exception? error)
    {
        foreach (ILogSink s in sinks) s.Write(level, category, message, error);
    }
}

/// <summary>Category logger. Cheap to copy; pass it to subsystems instead of using a global.</summary>
public readonly struct Logger
{
    private readonly ILogSink? _sink;
    private readonly string _category;
    private readonly LogLevel _minimum;

    public Logger(ILogSink sink, string category, LogLevel minimum = LogLevel.Info)
    {
        _sink = sink;
        _category = category;
        _minimum = minimum;
    }

    public static Logger None => default;

    public Logger For(string category) => _sink is null ? default : new Logger(_sink, category, _minimum);

    public bool IsEnabled(LogLevel level) => _sink is not null && level >= _minimum;

    public void Log(LogLevel level, string message, Exception? error = null)
    {
        if (IsEnabled(level)) _sink!.Write(level, _category, message, error);
    }

    public void Trace(string message) => Log(LogLevel.Trace, message);
    public void Debug(string message) => Log(LogLevel.Debug, message);
    public void Info(string message) => Log(LogLevel.Info, message);
    public void Warn(string message, Exception? error = null) => Log(LogLevel.Warning, message, error);
    public void Error(string message, Exception? error = null) => Log(LogLevel.Error, message, error);
}
