using System;
using System.Threading;
using RedStrata.Core.Diagnostics;
using RedStrata.World.Voxels;

namespace RedStrata.Lighting;

/// <summary>
/// Keeps exceptions of the game's light delegate out of the solver, which could not go on after one. A cell that fails counts
/// as clear. Only the first failure is logged, because the delegate runs for every cell. Any thread may
/// call it.
/// </summary>
internal sealed class SafeLight(LightPropsResolver light, Logger log)
{
    private int _logged;

    public LightProps Resolve(in CellInfo cell)
    {
        try
        {
            return light(in cell);
        }
        catch (Exception e)
        {
            if (Interlocked.Exchange(ref _logged, 1) == 0)
            {
                log.Error($"The light delegate failed for {cell}. Such cells let all light through.", e);
            }

            return default;
        }
    }
}
