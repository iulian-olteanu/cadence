namespace Cadence.Hosting.Abstractions;

/// <summary>
/// Decides whether this process may run a given occurrence. Use it to get one-run-per-occurrence across
/// replicas, e.g. an INSERT into a table with a unique key on (job, scheduled_for).
/// </summary>
public interface IOccurrenceGate
{
    ValueTask<bool> TryClaimAsync(string jobName, DateTimeOffset scheduledFor, CancellationToken cancellationToken);
}