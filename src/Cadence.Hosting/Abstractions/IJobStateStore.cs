using Cadence.Hosting.Models;

namespace Cadence.Hosting.Abstractions;

/// <summary>Stores <see cref="JobState"/>. The default is in-memory; plug in SQL/Redis for durability.</summary>
public interface IJobStateStore
{
    ValueTask<JobState?> LoadAsync(string jobName, CancellationToken cancellationToken);

    ValueTask SaveAsync(JobState state, CancellationToken cancellationToken);
}