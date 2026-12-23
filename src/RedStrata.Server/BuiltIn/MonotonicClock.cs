using System.Diagnostics;
using RedStrata.Net;

namespace RedStrata.Server.BuiltIn;

/// <summary>Production clock: milliseconds elapsed since construction, from the process monotonic timer.</summary>
public sealed class MonotonicClock : IClock
{
    private readonly Stopwatch _watch = Stopwatch.StartNew();

    /// <inheritdoc/>
    public long NowMs => (long)_watch.Elapsed.TotalMilliseconds;
}
