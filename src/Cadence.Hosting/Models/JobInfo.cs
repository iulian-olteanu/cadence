using Cadence.Hosting.Enums;

namespace Cadence.Hosting.Models;

/// <summary>Point-in-time view of a job.</summary>
public sealed record JobInfo(
    string Name,
    string Schedule,
    DateTimeOffset? NextDue,
    bool IsPaused,
    bool IsRunning,
    DateTimeOffset? LastScheduledFor,
    DateTimeOffset? LastStartedAt,
    DateTimeOffset? LastFinishedAt,
    JobOutcome? LastOutcome,
    string? LastError);