using Cadence.Hosting.Enums;

namespace Cadence.Hosting.Models;

/// <summary>Persisted per-job state; lets misfire handling survive restarts.</summary>
public sealed record JobState(string JobName)
{
    public DateTimeOffset? LastScheduledFor { get; init; }

    public DateTimeOffset? LastStartedAt { get; init; }

    public DateTimeOffset? LastFinishedAt { get; init; }

    public JobOutcome? LastOutcome { get; init; }

    public string? LastError { get; init; }
}