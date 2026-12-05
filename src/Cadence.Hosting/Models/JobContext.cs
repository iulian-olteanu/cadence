using Cadence.Hosting.Enums;

namespace Cadence.Hosting.Models;

/// <summary>Information about the current run.</summary>
public sealed class JobContext
{
    internal JobContext(
        string jobName, DateTimeOffset scheduledFor, DateTimeOffset firedAt, int attempt,
        int missedOccurrences, bool isManualTrigger, IServiceProvider services)
    {
        JobName = jobName;
        ScheduledFor = scheduledFor;
        FiredAt = firedAt;
        Attempt = attempt;
        MissedOccurrences = missedOccurrences;
        IsManualTrigger = isManualTrigger;
        Services = services;
    }

    public Guid RunId { get; } = Guid.NewGuid();

    public string JobName { get; }

    /// <summary>The occurrence this run is for (for manual triggers: the trigger time).</summary>
    public DateTimeOffset ScheduledFor { get; }

    /// <summary>When this attempt actually started.</summary>
    public DateTimeOffset FiredAt { get; }

    /// <summary>1-based attempt number (greater than 1 on retries).</summary>
    public int Attempt { get; }

    /// <summary>Occurrences folded into this run by <see cref="MisfirePolicy.FireOnce"/>/<see cref="MisfirePolicy.Skip"/>.</summary>
    public int MissedOccurrences { get; }

    public bool IsManualTrigger { get; }

    /// <summary>Scoped service provider for this run.</summary>
    public IServiceProvider Services { get; }
}