using System.Collections.Concurrent;
using Cadence.Hosting;
using Cadence.Hosting.Abstractions;
using Cadence.Hosting.Enums;
using Cadence.Hosting.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cadence.Tests;

internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    private long _ticks = start.UtcTicks;

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

    public void Set(DateTimeOffset value) => Interlocked.Exchange(ref _ticks, value.UtcTicks);

    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
}

internal sealed class RecordingListener : ISchedulerListener
{
    public ConcurrentQueue<(DateTimeOffset At, SkipReason Reason)> Skipped { get; } = new();

    public ConcurrentQueue<Exception> Failures { get; } = new();

    public ValueTask OnOccurrenceSkippedAsync(string jobName, DateTimeOffset scheduledFor, SkipReason reason)
    {
        Skipped.Enqueue((scheduledFor, reason));
        return default;
    }

    public ValueTask OnJobFailedAsync(JobContext context, Exception exception, bool willRetry)
    {
        Failures.Enqueue(exception);
        return default;
    }
}

internal sealed class DenyAllGate : IOccurrenceGate
{
    public ValueTask<bool> TryClaimAsync(string jobName, DateTimeOffset scheduledFor, CancellationToken cancellationToken) =>
        ValueTask.FromResult(false);
}

public sealed class CountingJob(CountingJob.Counter counter) : IScheduledJob
{
    public sealed class Counter
    {
        public int Value;
    }

    public Task ExecuteAsync(JobContext context, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref counter.Value);
        return Task.CompletedTask;
    }
}

public class SchedulerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 10, 0, 0, 500, TimeSpan.Zero);

    private static (ServiceProvider Services, CadenceScheduler Scheduler) Build(
        ManualTimeProvider time,
        Action<CadenceBuilder>? jobs = null,
        Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        var builder = services.AddCadence();
        jobs?.Invoke(builder);
        configure?.Invoke(services);
        var sp = services.BuildServiceProvider();
        return (sp, sp.GetRequiredService<CadenceScheduler>());
    }

    private static async Task TickAsync(CadenceScheduler scheduler)
    {
        await scheduler.TickAsync();
        await scheduler.WaitForIdleAsync();
    }

    private static DateTimeOffset At(int h, int m, int s) => new(2026, 12, 5, h, m, s, TimeSpan.Zero);

    [Fact]
    public async Task Fires_when_due_and_not_before()
    {
        var time = new ManualTimeProvider(T0);
        var runs = new ConcurrentQueue<JobContext>();
        var (sp, s) = Build(time, b => b.AddJob("j", "*/10 * * * * *", (ctx, _) => { runs.Enqueue(ctx); return Task.CompletedTask; }));
        await using var _ = sp;

        await TickAsync(s);
        Assert.Empty(runs);
        Assert.Equal(At(10, 0, 10), s.GetJob("j")!.NextDue);

        time.Set(At(10, 0, 9));
        await TickAsync(s);
        Assert.Empty(runs);

        time.Set(At(10, 0, 10).AddMilliseconds(300));
        await TickAsync(s);
        var run = Assert.Single(runs);
        Assert.Equal(At(10, 0, 10), run.ScheduledFor);
        Assert.Equal(0, run.MissedOccurrences);
        Assert.Equal(At(10, 0, 20), s.GetJob("j")!.NextDue);
        Assert.Equal(JobOutcome.Succeeded, s.GetJob("j")!.LastOutcome);
    }

    [Fact]
    public async Task FireOnce_folds_missed_occurrences()
    {
        var time = new ManualTimeProvider(T0);
        var runs = new ConcurrentQueue<JobContext>();
        var (sp, s) = Build(time, b => b.AddJob("j", "*/10 * * * * *", (ctx, _) => { runs.Enqueue(ctx); return Task.CompletedTask; }));
        await using var _ = sp;
        await TickAsync(s);

        time.Set(At(10, 1, 0));
        await TickAsync(s);
        var run = Assert.Single(runs);
        Assert.Equal(At(10, 1, 0), run.ScheduledFor);
        Assert.Equal(5, run.MissedOccurrences);
    }

    [Fact]
    public async Task FireAll_replays_in_order()
    {
        var time = new ManualTimeProvider(T0);
        var runs = new ConcurrentQueue<DateTimeOffset>();
        var (sp, s) = Build(time, b => b.AddJob("j", "*/10 * * * * *",
            (ctx, _) => { runs.Enqueue(ctx.ScheduledFor); return Task.CompletedTask; },
            o => o.MisfirePolicy = MisfirePolicy.FireAll));
        await using var _ = sp;
        await TickAsync(s);

        time.Set(At(10, 1, 0));
        await TickAsync(s);
        Assert.Equal(Enumerable.Range(1, 6).Select(i => At(10, 0, 0).AddSeconds(i * 10)), runs.ToArray());
    }

    [Fact]
    public async Task Skip_drops_late_occurrences()
    {
        var time = new ManualTimeProvider(T0);
        var listener = new RecordingListener();
        int runs = 0;
        var (sp, s) = Build(time,
            b => b.AddJob("j", "*/10 * * * * *", (_, _) => { Interlocked.Increment(ref runs); return Task.CompletedTask; },
                o => { o.MisfirePolicy = MisfirePolicy.Skip; o.MisfireThreshold = TimeSpan.FromSeconds(5); }),
            services => services.AddSingleton<ISchedulerListener>(listener));
        await using var _ = sp;
        await TickAsync(s);

        time.Set(At(10, 1, 7)); // latest due 10:01:00 is 7s late
        await TickAsync(s);
        Assert.Equal(0, runs);
        Assert.Equal(6, listener.Skipped.Count);

        time.Set(At(10, 1, 12)); // 10:01:10 is 2s late -> runs
        await TickAsync(s);
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task SkipIfRunning_prevents_overlap()
    {
        var time = new ManualTimeProvider(T0);
        var listener = new RecordingListener();
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        int runs = 0;
        var (sp, s) = Build(time,
            b => b.AddJob("j", "*/10 * * * * *", async (_, _) =>
            {
                Interlocked.Increment(ref runs);
                started.TrySetResult();
                await release.Task;
            }),
            services => services.AddSingleton<ISchedulerListener>(listener));
        await using var _ = sp;
        await s.TickAsync();

        time.Set(At(10, 0, 10));
        await s.TickAsync();
        await started.Task;
        Assert.True(s.GetJob("j")!.IsRunning);

        time.Set(At(10, 0, 20));
        await s.TickAsync();
        Assert.Single(listener.Skipped);
        Assert.Equal(SkipReason.AlreadyRunning, listener.Skipped.Single().Reason);

        release.SetResult();
        await s.WaitForIdleAsync();
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task Allow_concurrency_overlaps()
    {
        var time = new ManualTimeProvider(T0);
        var release = new TaskCompletionSource();
        int runs = 0;
        var (sp, s) = Build(time, b => b.AddJob("j", "*/10 * * * * *", async (_, _) =>
        {
            Interlocked.Increment(ref runs);
            await release.Task;
        }, o => o.Concurrency = ConcurrencyPolicy.Allow));
        await using var _ = sp;
        await s.TickAsync();

        time.Set(At(10, 0, 10));
        await s.TickAsync();
        time.Set(At(10, 0, 20));
        await s.TickAsync();

        release.SetResult();
        await s.WaitForIdleAsync();
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task Pause_resume_and_trigger()
    {
        var time = new ManualTimeProvider(T0);
        var runs = new ConcurrentQueue<JobContext>();
        var (sp, s) = Build(time, b => b.AddJob("j", "*/10 * * * * *", (ctx, _) => { runs.Enqueue(ctx); return Task.CompletedTask; }));
        await using var _ = sp;
        await TickAsync(s);

        Assert.True(s.Pause("j"));
        time.Set(At(10, 0, 30));
        await TickAsync(s);
        Assert.Empty(runs);

        Assert.True(s.Trigger("j")); // manual trigger works while paused
        await TickAsync(s);
        Assert.True(Assert.Single(runs).IsManualTrigger);

        Assert.True(s.Resume("j"));
        Assert.Equal(At(10, 0, 40), s.GetJob("j")!.NextDue); // paused occurrences not replayed
        Assert.False(s.Pause("missing"));
    }

    [Fact]
    public async Task Retries_then_succeeds()
    {
        var time = new ManualTimeProvider(T0);
        var attempts = new ConcurrentQueue<int>();
        var (sp, s) = Build(time, b => b.AddJob("j", "*/10 * * * * *", (ctx, _) =>
        {
            attempts.Enqueue(ctx.Attempt);
            return ctx.Attempt < 3 ? throw new InvalidOperationException("boom") : Task.CompletedTask;
        }, o => { o.MaxRetries = 2; o.RetryDelay = TimeSpan.Zero; }));
        await using var _ = sp;
        await TickAsync(s);

        time.Set(At(10, 0, 10));
        await TickAsync(s);
        Assert.Equal(new[] { 1, 2, 3 }, attempts.ToArray());
        Assert.Equal(JobOutcome.Succeeded, s.GetJob("j")!.LastOutcome);
    }

    [Fact]
    public async Task Failure_is_recorded()
    {
        var time = new ManualTimeProvider(T0);
        var listener = new RecordingListener();
        var (sp, s) = Build(time,
            b => b.AddJob("j", "*/10 * * * * *", (_, _) => throw new InvalidOperationException("boom")),
            services => services.AddSingleton<ISchedulerListener>(listener));
        await using var _ = sp;
        await TickAsync(s);

        time.Set(At(10, 0, 10));
        await TickAsync(s);
        var info = s.GetJob("j")!;
        Assert.Equal(JobOutcome.Failed, info.LastOutcome);
        Assert.Equal("boom", info.LastError);
        Assert.Single(listener.Failures);
        Assert.Equal(At(10, 0, 20), info.NextDue); // schedule continues
    }

    [Fact]
    public async Task Timeout_cancels_the_job()
    {
        var time = new ManualTimeProvider(T0);
        var (sp, s) = Build(time, b => b.AddJob("j", "*/10 * * * * *",
            (_, ct) => Task.Delay(Timeout.Infinite, ct),
            o => o.Timeout = TimeSpan.FromMilliseconds(50)));
        await using var _ = sp;
        await TickAsync(s);

        time.Set(At(10, 0, 10));
        await TickAsync(s);
        Assert.Equal(JobOutcome.TimedOut, s.GetJob("j")!.LastOutcome);
    }

    [Fact]
    public async Task Persisted_state_drives_misfire_after_restart()
    {
        var time = new ManualTimeProvider(At(10, 0, 30));
        var store = new InMemoryJobStateStore();
        await store.SaveAsync(new JobState("j") { LastScheduledFor = At(9, 59, 0) }, default);
        var runs = new ConcurrentQueue<JobContext>();
        var (sp, s) = Build(time,
            b => b.AddJob("j", "0 * * * * *", (ctx, _) => { runs.Enqueue(ctx); return Task.CompletedTask; }),
            services => services.AddSingleton<IJobStateStore>(store));
        await using var _ = sp;

        await TickAsync(s);
        Assert.Equal(At(10, 0, 0), Assert.Single(runs).ScheduledFor);
        Assert.Equal(At(10, 0, 0), (await store.LoadAsync("j", default))!.LastScheduledFor);
    }

    [Fact]
    public async Task Typed_job_is_resolved_from_scope()
    {
        var time = new ManualTimeProvider(T0);
        var counter = new CountingJob.Counter();
        var (sp, s) = Build(time,
            b => b.AddJob<CountingJob>("typed", "*/10 * * * * *"),
            services => services.AddSingleton(counter));
        await using var _ = sp;
        await TickAsync(s);

        time.Set(At(10, 0, 10));
        await TickAsync(s);
        Assert.Equal(1, counter.Value);
    }

    [Fact]
    public async Task Runtime_one_shot_in_the_past_fires_and_is_removed()
    {
        var time = new ManualTimeProvider(T0);
        int runs = 0;
        var (sp, s) = Build(time);
        await using var _ = sp;

        s.ScheduleOnce("once", T0.AddMinutes(-5), (_, _) => { Interlocked.Increment(ref runs); return Task.CompletedTask; });
        await TickAsync(s);
        Assert.Equal(1, runs);
        Assert.Null(s.GetJob("once"));
    }

    [Fact]
    public async Task Runtime_cron_and_unschedule()
    {
        var time = new ManualTimeProvider(T0);
        int runs = 0;
        var (sp, s) = Build(time);
        await using var _ = sp;

        s.Schedule("rt", "*/10 * * * * *", (_, _) => { Interlocked.Increment(ref runs); return Task.CompletedTask; });
        time.Set(At(10, 0, 10));
        await TickAsync(s); // initialised from registration time, so 10:00:10 is still caught
        Assert.Equal(1, runs);

        Assert.True(s.Unschedule("rt"));
        time.Set(At(10, 0, 20));
        await TickAsync(s);
        Assert.Equal(1, runs);
        Assert.Empty(s.GetJobs());
    }

    [Fact]
    public async Task Unclaimed_occurrence_does_not_run()
    {
        var time = new ManualTimeProvider(T0);
        int runs = 0;
        var (sp, s) = Build(time,
            b => b.AddJob("j", "*/10 * * * * *", (_, _) => { Interlocked.Increment(ref runs); return Task.CompletedTask; })
                  .UseOccurrenceGate<DenyAllGate>());
        await using var _ = sp;
        await TickAsync(s);

        time.Set(At(10, 0, 10));
        await TickAsync(s);
        Assert.Equal(0, runs);
    }

    [Fact]
    public void Duplicate_names_are_rejected()
    {
        var time = new ManualTimeProvider(T0);
        Assert.Throws<InvalidOperationException>(() => Build(time, b => b
            .AddJob("dup", "* * * * *", (_, _) => Task.CompletedTask)
            .AddJob("dup", "* * * * *", (_, _) => Task.CompletedTask)));
    }

    [Fact]
    public void Invalid_cron_fails_at_registration()
    {
        var services = new ServiceCollection();
        Assert.Throws<CronFormatException>(() => services.AddCadence().AddJob("bad", "61 * * * *", (_, _) => Task.CompletedTask));
    }

    [Fact]
    public async Task Shutdown_cancels_running_jobs()
    {
        var time = new ManualTimeProvider(T0);
        var started = new TaskCompletionSource();
        var (sp, s) = Build(time, b => b.AddJob("j", "*/10 * * * * *", async (_, ct) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        }));
        await using var _ = sp;
        await s.TickAsync();

        time.Set(At(10, 0, 10));
        await s.TickAsync();
        await started.Task;

        await s.ShutdownAsync();
        Assert.Equal(JobOutcome.Canceled, s.GetJob("j")!.LastOutcome);
    }
}
