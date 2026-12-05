using Cadence.Hosting.Enums;

namespace Cadence.Hosting.Models;

/// <summary>Per-job behaviour.</summary>
public sealed class JobOptions
{
    /// <summary>Time zone for cron schedules. Defaults to <see cref="SchedulerOptions.DefaultTimeZone"/>.</summary>
    public TimeZoneInfo? TimeZone { get; set; }

    public MisfirePolicy MisfirePolicy { get; set; } = MisfirePolicy.FireOnce;

    /// <summary>Lateness tolerated by <see cref="MisfirePolicy.Skip"/>.</summary>
    public TimeSpan MisfireThreshold { get; set; } = TimeSpan.FromSeconds(5);

    public ConcurrencyPolicy Concurrency { get; set; } = ConcurrencyPolicy.SkipIfRunning;

    /// <summary>Per-attempt timeout. The job's token is cancelled when it elapses.</summary>
    public TimeSpan? Timeout { get; set; }

    public int MaxRetries { get; set; }

    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(10);

    public bool StartPaused { get; set; }

    internal JobOptions Clone() => (JobOptions)MemberwiseClone();
}