using Cadence.Hosting.Models;
using Cadence.Schedules.Abstractions;

namespace Cadence.Hosting.Abstractions;

/// <summary>Runtime control of scheduled jobs.</summary>
public interface IJobScheduler
{
    TimeZoneInfo DefaultTimeZone { get; }

    /// <summary>Adds a job, or replaces an existing job with the same name.</summary>
    void Schedule(string name, ISchedule schedule, JobInvoker job, JobOptions? options = null);

    /// <summary>Adds a job class, or replaces an existing job with the same name.</summary>
    void Schedule<TJob>(string name, ISchedule schedule, JobOptions? options = null) where TJob : class, IScheduledJob;

    bool Unschedule(string name);

    bool Pause(string name);

    /// <summary>Resumes a paused job. Occurrences missed while paused are not replayed.</summary>
    bool Resume(string name);

    /// <summary>Runs the job on the next tick without affecting its schedule.</summary>
    bool Trigger(string name);

    JobInfo? GetJob(string name);

    IReadOnlyList<JobInfo> GetJobs();
}