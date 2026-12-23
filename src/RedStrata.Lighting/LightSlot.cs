using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using RedStrata.Core.Mathematics;
using RedStrata.World.Voxels;

namespace RedStrata.Lighting;

/// <summary>
/// Everything that the isolated solve of one column needs. The owner thread fills it. If a job solves it, only the job touches
/// <see cref="Solver"/>, <see cref="Cells"/> and <see cref="Error"/> from the start until it puts the slot into the queue of
/// finished ones; the other members always belong to the owner thread, except <see cref="Cancelled"/>.
/// </summary>
internal sealed class LightSlot(int sectionCount, LightPropsResolver props, ConcurrentQueue<LightSlot>? finished = null)
{
    /// <summary>Edits that are kept to be repeated on the result.</summary>
    public const int MaxEdits = 512;

    private const int StepsPerLook = 1024;

    /// <summary>Set by the owner thread when nobody wants the result any more, so that the job ends early.</summary>
    public volatile bool Cancelled;

    public ColumnSolver Solver { get; } = new(sectionCount);

    public ColumnCells Cells { get; } = new();

    /// <summary>Why the job could not solve the column.</summary>
    public Exception? Error { get; private set; }

    /// <summary>The column that gets the result; null if the slot is unused or cancelled.</summary>
    public ColumnLight? Column { get; set; }

    /// <summary>Key of <see cref="Column"/>.</summary>
    public long Key { get; set; }

    /// <summary><see cref="Cells"/> holds the column.</summary>
    public bool Captured { get; set; }

    /// <summary>Cells of the column that changed since the solve started, each once.</summary>
    public List<Int3> Edits { get; } = new(MaxEdits);

    /// <summary>Makes it ready for the next column.</summary>
    public void Clear()
    {
        Cells.Clear();
        Edits.Clear();
        Column = null;
        Error = null;
        Captured = false;
        Cancelled = false;
    }

    /// <summary>Solves the captured column on a worker and hands the slot back.</summary>
    public void Run()
    {
        try
        {
            while (!Cancelled && !Solver.Filled)
            {
                Solver.FillFrom(Cells, props, 1);
            }

            while (!Cancelled && !Solver.Done)
            {
                Solver.Solve(StepsPerLook);
            }
        }
        catch (Exception e)
        {
            Error = e;
        }

        finished!.Enqueue(this); // from here on it belongs to the owner thread again
    }
}
