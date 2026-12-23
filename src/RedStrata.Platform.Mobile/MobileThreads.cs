using System;

namespace RedStrata.Platform.Mobile;

public static class MobileThreads
{
    private const int MinWorkers = 2;
    private const int MaxWorkers = 4;

    /// <summary>
    /// Job threads for one world from the top frequency of each core: the cores faster than the slowest cluster (all cores if they are alike)
    /// minus one for the game thread, clamped to 2..4. Values of 0 or less stand for unreadable cores and are skipped.
    /// </summary>
    public static int SuggestWorkers(ReadOnlySpan<int> maxCoreFrequencies)
    {
        int slowest = int.MaxValue;
        foreach (int frequency in maxCoreFrequencies)
        {
            if (frequency > 0)
            {
                slowest = Math.Min(slowest, frequency);
            }
        }

        int cores = 0;
        int fast = 0;
        foreach (int frequency in maxCoreFrequencies)
        {
            cores += frequency > 0 ? 1 : 0;
            fast += frequency > slowest ? 1 : 0;
        }

        return Math.Clamp((fast > 0 ? fast : cores) - 1, MinWorkers, MaxWorkers);
    }
}
