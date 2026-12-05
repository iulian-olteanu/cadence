using Cadence.Hosting.Models;

namespace Cadence.Hosting.Enums;

/// <summary>What to do when one or more occurrences were missed (host down, paused clock, long tick).</summary>
public enum MisfirePolicy
{
    /// <summary>Run once for the latest missed occurrence; <see cref="JobContext.MissedOccurrences"/> reports the rest.</summary>
    FireOnce = 0,

    /// <summary>Run only if the latest occurrence is within <see cref="JobOptions.MisfireThreshold"/>; otherwise skip.</summary>
    Skip = 1,

    /// <summary>Run every missed occurrence back-to-back (capped by <see cref="SchedulerOptions.MaxCatchUpOccurrences"/>).</summary>
    FireAll = 2,
}