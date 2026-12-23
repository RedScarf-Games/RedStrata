using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace RedStrata.Core.Diagnostics;

/// <summary>Monotonic counter, safe to increment from any thread.</summary>
public sealed class Counter(string name)
{
    private long _value;
    public string Name { get; } = name;
    public long Value => Interlocked.Read(ref _value);
    public void Add(long delta = 1) => Interlocked.Add(ref _value, delta);
}

/// <summary>Last-value gauge.</summary>
public sealed class Gauge(string name)
{
    private long _bits;
    public string Name { get; } = name;
    public double Value => BitConverter.Int64BitsToDouble(Interlocked.Read(ref _bits));
    public void Set(double value) => Interlocked.Exchange(ref _bits, BitConverter.DoubleToInt64Bits(value));
}

/// <summary>Rolling window of samples (e.g. tick milliseconds) with percentile queries. Not allocation-free on query.</summary>
public sealed class Histogram
{
    private readonly double[] _samples;
    private int _next;
    private long _count;
    private double _max;
    private readonly object _gate = new();

    public Histogram(string name, int window = 1200)
    {
        Name = name;
        _samples = new double[window];
    }

    public string Name { get; }
    public long Count => Interlocked.Read(ref _count);

    public void Record(double value)
    {
        lock (_gate)
        {
            _samples[_next] = value;
            _next = (_next + 1) % _samples.Length;
            _count++;
            if (value > _max) _max = value;
        }
    }

    public HistogramSnapshot Snapshot()
    {
        lock (_gate)
        {
            int n = (int)Math.Min(_count, _samples.Length);
            if (n == 0) return new HistogramSnapshot(Name, 0, 0, 0, 0, 0, _max);
            var copy = new double[n];
            Array.Copy(_samples, copy, n);
            Array.Sort(copy);
            double sum = 0;
            foreach (double v in copy) sum += v;
            return new HistogramSnapshot(Name, _count, sum / n, copy[n / 2], copy[Math.Min(n - 1, (int)(n * 0.99))], copy[n - 1], _max);
        }
    }
}

public readonly record struct HistogramSnapshot(string Name, long Count, double Mean, double P50, double P99, double WindowMax, double AllTimeMax);

/// <summary>Named metrics of one host (server, client, world). Exposed to tools, metrics files and MCP.</summary>
public sealed class MetricsRegistry
{
    private readonly Dictionary<string, object> _metrics = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public Counter Counter(string name) => GetOrAdd(name, static n => new Counter(n));
    public Gauge Gauge(string name) => GetOrAdd(name, static n => new Gauge(n));
    public Histogram Histogram(string name, int window = 1200) => GetOrAdd(name, n => new Histogram(n, window));

    private T GetOrAdd<T>(string name, Func<string, T> factory) where T : class
    {
        lock (_gate)
        {
            if (_metrics.TryGetValue(name, out object? m))
                return m as T ?? throw new InvalidOperationException($"Metric '{name}' already exists with another type.");
            T created = factory(name);
            _metrics.Add(name, created);
            return created;
        }
    }

    /// <summary>Copies all metric values, sorted by name.</summary>
    public List<KeyValuePair<string, string>> Describe()
    {
        var result = new List<KeyValuePair<string, string>>();
        lock (_gate)
        {
            foreach ((string name, object m) in _metrics)
            {
                string value = m switch
                {
                    Counter c => c.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Gauge g => g.Value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
                    Histogram h => Format(h.Snapshot()),
                    _ => "?",
                };
                result.Add(new(name, value));
            }
        }
        result.Sort(static (a, b) => string.CompareOrdinal(a.Key, b.Key));
        return result;
    }

    private static string Format(HistogramSnapshot s) => FormattableString.Invariant(
        $"n={s.Count} mean={s.Mean:0.###} p50={s.P50:0.###} p99={s.P99:0.###} max={s.AllTimeMax:0.###}");
}

/// <summary>Measures a scope in milliseconds into a histogram: <c>using (new TimedScope(hist)) { … }</c>.</summary>
public readonly struct TimedScope : IDisposable
{
    private readonly Histogram _target;
    private readonly long _start;

    public TimedScope(Histogram target)
    {
        _target = target;
        _start = Stopwatch.GetTimestamp();
    }

    public void Dispose() => _target.Record(Stopwatch.GetElapsedTime(_start).TotalMilliseconds);
}
