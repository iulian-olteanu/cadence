using Cadence.Hosting.Abstractions;
using Cadence.Hosting.Models;
using Cadence.Schedules;

namespace Cadence.Hosting;

public static class JobSchedulerExtensions
{
    /// <summary>Schedules a delegate on a cron expression, in <c>options.TimeZone</c> or the scheduler default.</summary>
    public static void Schedule(this IJobScheduler scheduler, string name, string cron, JobInvoker job, Action<JobOptions>? configure = null)
    {
        var options = Configure(configure);
        scheduler.Schedule(name, new CronSchedule(CronExpression.Parse(cron), options.TimeZone ?? scheduler.DefaultTimeZone), job, options);
    }

    public static void Schedule<TJob>(this IJobScheduler scheduler, string name, string cron, Action<JobOptions>? configure = null)
        where TJob : class, IScheduledJob
    {
        var options = Configure(configure);
        scheduler.Schedule<TJob>(name, new CronSchedule(CronExpression.Parse(cron), options.TimeZone ?? scheduler.DefaultTimeZone), options);
    }

    /// <summary>Runs a delegate once at <paramref name="at"/> (immediately if already past). The job is removed afterwards.</summary>
    public static void ScheduleOnce(this IJobScheduler scheduler, string name, DateTimeOffset at, JobInvoker job, Action<JobOptions>? configure = null) =>
        scheduler.Schedule(name, new OneShotSchedule(at), job, Configure(configure));

    public static void ScheduleEvery(this IJobScheduler scheduler, string name, TimeSpan interval, JobInvoker job, Action<JobOptions>? configure = null) =>
        scheduler.Schedule(name, new IntervalSchedule(interval), job, Configure(configure));

    private static JobOptions Configure(Action<JobOptions>? configure)
    {
        var options = new JobOptions();
        configure?.Invoke(options);
        return options;
    }
}