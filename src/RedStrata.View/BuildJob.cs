using System;
using RedStrata.Core.Jobs;

namespace RedStrata.View;

/// <summary>One slot for a section that a worker builds. All members except the job itself belong to the main thread.</summary>
internal sealed class BuildJob(ISectionBuild build, int slot)
{
    private static readonly Action<object?> Run = static state =>
    {
        var job = (BuildJob)state!;
        if (!job._cancelled)
        {
            job.Build.Build();
        }
    };

    private volatile bool _cancelled;

    public ISectionBuild Build { get; } = build;

    public int Slot { get; } = slot;

    /// <summary>The result is taken together with those of an <see cref="EditGroup"/>.</summary>
    public bool Grouped { get; private set; }

    public SectionPos Section { get; private set; }

    /// <summary>Version of the section when it was gathered.</summary>
    public long Version { get; private set; }

    /// <summary>Null when the slot is free.</summary>
    public JobHandle? Handle { get; private set; }

    public void Start(JobScheduler jobs, SectionPos section, long version, JobPriority priority, bool grouped)
    {
        Grouped = grouped;
        Section = section;
        Version = version;
        Handle = jobs.Schedule(Run, this, priority);
    }

    public void Free()
    {
        Build.Release();
        Handle = null;
    }

    /// <summary>A job that has not begun will do nothing.</summary>
    public void Cancel() => _cancelled = true;
}
