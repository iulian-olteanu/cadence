using Cadence.Hosting.Abstractions;
using Cadence.Hosting.Enums;
using Cadence.Hosting.Models;
using Cadence.Schedules;
using Cadence.Schedules.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cadence.Hosting;

public static class CadenceServiceCollectionExtensions
{
    /// <summary>Registers the scheduler and its background service.</summary>
    public static CadenceBuilder AddCadence(this IServiceCollection services, Action<SchedulerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<SchedulerOptions>();
        if (configure is not null) services.Configure(configure);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IJobStateStore, InMemoryJobStateStore>();
        services.TryAddSingleton<IOccurrenceGate, AlwaysClaimOccurrenceGate>();
        services.TryAddSingleton(sp => new CadenceScheduler(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<IOptions<SchedulerOptions>>(),
            sp.GetRequiredService<IJobStateStore>(),
            sp.GetRequiredService<IOccurrenceGate>(),
            sp.GetServices<ISchedulerListener>(),
            sp.GetRequiredService<ILogger<CadenceScheduler>>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetServices<JobDefinition>()));
        services.TryAddSingleton<IJobScheduler>(sp => sp.GetRequiredService<CadenceScheduler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, CadenceHostedService>());

        return new CadenceBuilder(services);
    }
}

/// <summary>Fluent registration of jobs and extension points.</summary>
public sealed class CadenceBuilder
{
    internal CadenceBuilder(IServiceCollection services) => Services = services;

    public IServiceCollection Services { get; }

    /// <summary>Registers a job class on a cron schedule. The expression is validated immediately.</summary>
    public CadenceBuilder AddJob<TJob>(string name, string cron, Action<JobOptions>? configure = null)
        where TJob : class, IScheduledJob
    {
        var expression = CronExpression.Parse(cron);
        Services.TryAddScoped<TJob>();
        return Add(name, tz => new CronSchedule(expression, tz), JobInvokers.Create<TJob>(), configure);
    }

    public CadenceBuilder AddJob<TJob>(string name, ISchedule schedule, Action<JobOptions>? configure = null)
        where TJob : class, IScheduledJob
    {
        ArgumentNullException.ThrowIfNull(schedule);
        Services.TryAddScoped<TJob>();
        return Add(name, _ => schedule, JobInvokers.Create<TJob>(), configure);
    }

    /// <summary>Registers a delegate job on a cron schedule. The expression is validated immediately.</summary>
    public CadenceBuilder AddJob(string name, string cron, JobInvoker job, Action<JobOptions>? configure = null)
    {
        var expression = CronExpression.Parse(cron);
        return Add(name, tz => new CronSchedule(expression, tz), job, configure);
    }

    public CadenceBuilder AddJob(string name, ISchedule schedule, JobInvoker job, Action<JobOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        return Add(name, _ => schedule, job, configure);
    }

    public CadenceBuilder UseStateStore<TStore>() where TStore : class, IJobStateStore
    {
        Services.Replace(ServiceDescriptor.Singleton<IJobStateStore, TStore>());
        return this;
    }

    public CadenceBuilder UseOccurrenceGate<TGate>() where TGate : class, IOccurrenceGate
    {
        Services.Replace(ServiceDescriptor.Singleton<IOccurrenceGate, TGate>());
        return this;
    }

    public CadenceBuilder AddListener<TListener>() where TListener : class, ISchedulerListener
    {
        Services.TryAddEnumerable(ServiceDescriptor.Singleton<ISchedulerListener, TListener>());
        return this;
    }

    private CadenceBuilder Add(string name, Func<TimeZoneInfo, ISchedule> schedule, JobInvoker job, Action<JobOptions>? configure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(job);
        var options = new JobOptions();
        configure?.Invoke(options);
        Services.AddSingleton(new JobDefinition(name, schedule, job, options));
        return this;
    }
}