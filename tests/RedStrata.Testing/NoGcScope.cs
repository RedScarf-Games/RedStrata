using System;
using System.Runtime;

namespace RedStrata.Testing;

/// <summary>
/// A stretch of a test with no garbage collections, so that <see cref="GC.GetAllocatedBytesForCurrentThread"/> counts only
/// what the measured code allocates. Open it before the warm-up and dispose it after the last read of the counter.
/// </summary>
/// <remarks>
/// Two effects of a collection show up as allocations in code that has none:
/// a background GC (for example one started by an earlier test) adds the unused rest of the thread's allocation context
/// to the counter, a few KB; and under high memory pressure a gen2 GC makes <c>ArrayPool.Shared</c> drop its cached
/// arrays, so the next rent allocates. The second is why the warm-up must run inside the scope.
/// </remarks>
public readonly struct NoGcScope : IDisposable
{
    /// <summary>Room for the warm-up; far more than a warmed-up path needs.</summary>
    private const long Budget = 16 * 1024 * 1024;

    /// <summary>Collects, waits for the finalizers that trim the pools, then holds off further collections.</summary>
    public static NoGcScope Enter()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Assert.True(GC.TryStartNoGCRegion(Budget, disallowFullBlockingGC: true), "could not start a no-GC region");
        return new NoGcScope();
    }

    /// <summary>Ends the region and fails the test if a collection broke it.</summary>
    public void Dispose()
    {
        Assert.True(GCSettings.LatencyMode == GCLatencyMode.NoGCRegion, "a GC ran during the allocation measurement");
        GC.EndNoGCRegion();
    }
}
