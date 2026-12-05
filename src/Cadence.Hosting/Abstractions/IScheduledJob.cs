using Cadence.Hosting.Models;

namespace Cadence.Hosting.Abstractions;

/// <summary>A job class. Resolved from a fresh DI scope for every run.</summary>
public interface IScheduledJob
{
    Task ExecuteAsync(JobContext context, CancellationToken cancellationToken);
}