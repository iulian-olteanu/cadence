namespace Cadence.Hosting.Models;

/// <summary>Scheduler-wide settings.</summary>
public sealed class SchedulerOptions
{
    /// <summary>How often the scheduler checks for due work. Default 1 second.</summary>
    public TimeSpan TickInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Align ticks to multiples of <see cref="TickInterval"/> since the epoch (e.g. whole seconds).</summary>
    public bool AlignTicks { get; set; } = true;

    public TimeZoneInfo DefaultTimeZone { get; set; } = TimeZoneInfo.Utc;

    /// <summary>Global cap on concurrently executing jobs. 0 = unbounded.</summary>
    public int MaxConcurrentJobs { get; set; }

    /// <summary>How long shutdown waits for running jobs after cancelling them.</summary>
    public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Upper bound on missed occurrences enumerated per job per tick.</summary>
    public int MaxCatchUpOccurrences { get; set; } = 100;
}