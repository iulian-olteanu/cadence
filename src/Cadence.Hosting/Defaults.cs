using System.Collections.Concurrent;
using Cadence.Hosting.Abstractions;
using Cadence.Hosting.Models;
using Cadence.Schedules;
using Microsoft.Extensions.DependencyInjection;

namespace Cadence.Hosting;

/// <summary>Process-local state store (lost on restart).</summary>
public sealed class InMemoryJobStateStore : IJobStateStore
{
    private readonly ConcurrentDictionary<string, JobState> _states = new(StringComparer.Ordinal);

    public ValueTask<JobState?> LoadAsync(string jobName, CancellationToken cancellationToken) =>
        ValueTask.FromResult(_states.GetValueOrDefault(jobName));

    public ValueTask SaveAsync(JobState state, CancellationToken cancellationToken)
    {
        _states[state.JobName] = state;
        return ValueTask.CompletedTask;
    }
}

/// <summary>Single-instance default: every occurrence is claimed.</summary>
public sealed class AlwaysClaimOccurrenceGate : IOccurrenceGate
{
    public ValueTask<bool> TryClaimAsync(string jobName, DateTimeOffset scheduledFor, CancellationToken cancellationToken) =>
        ValueTask.FromResult(true);
}

internal static class JobInvokers
{
    public static JobInvoker Create<TJob>() where TJob : class, IScheduledJob => async (ctx, ct) =>
    {
        if (ctx.Services.GetService<TJob>() is { } registered)
        {
            await registered.ExecuteAsync(ctx, ct).ConfigureAwait(false);
            return;
        }

        var job = ActivatorUtilities.CreateInstance<TJob>(ctx.Services);
        try
        {
            await job.ExecuteAsync(ctx, ct).ConfigureAwait(false);
        }
        finally
        {
            switch (job)
            {
                case IAsyncDisposable ad:
                    await ad.DisposeAsync().ConfigureAwait(false);
                    break;
                case IDisposable d:
                    d.Dispose();
                    break;
            }
        }
    };
}
