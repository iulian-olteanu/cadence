using Cadence.Hosting.Enums;
using Cadence.Hosting.Models;

namespace Cadence.Hosting.Abstractions;

/// <summary>Lifecycle hooks (metrics, auditing). All members are optional.</summary>
public interface ISchedulerListener
{
    ValueTask OnJobStartingAsync(JobContext context) => default;

    ValueTask OnJobCompletedAsync(JobContext context, TimeSpan duration) => default;

    ValueTask OnJobFailedAsync(JobContext context, Exception exception, bool willRetry) => default;

    ValueTask OnOccurrenceSkippedAsync(string jobName, DateTimeOffset scheduledFor, SkipReason reason) => default;
}