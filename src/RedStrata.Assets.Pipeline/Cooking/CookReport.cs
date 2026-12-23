using System;
using System.Collections.Generic;

namespace RedStrata.Assets.Pipeline.Cooking;

/// <summary>A source file that failed to cook.</summary>
public sealed record CookError(string Path, string Message);

/// <summary>Outcome of a directory cook.</summary>
public sealed class CookReport
{
    public CookReport(IReadOnlyList<CookedAsset> assets, IReadOnlyList<CookError> errors, TimeSpan elapsed)
    {
        Assets = assets;
        Errors = errors;
        Elapsed = elapsed;
    }

    /// <summary>Successfully cooked assets, sorted by source path.</summary>
    public IReadOnlyList<CookedAsset> Assets { get; }

    public IReadOnlyList<CookError> Errors { get; }

    public TimeSpan Elapsed { get; }

    public int Cooked
    {
        get
        {
            int n = 0;
            foreach (CookedAsset asset in Assets)
            {
                if (!asset.CacheHit)
                {
                    n++;
                }
            }

            return n;
        }
    }

    public int Skipped => Assets.Count - Cooked;

    public int Failed => Errors.Count;
}
