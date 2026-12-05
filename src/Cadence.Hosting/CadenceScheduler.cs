using System.Collections.Concurrent;
using Cadence.Hosting.Abstractions;
using Cadence.Hosting.Enums;
using Cadence.Hosting.Models;
using Cadence.Schedules;
using Cadence.Schedules.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cadence.Hosting;

/// <summary>
/// The scheduling engine. Every call to <see cref="TickAsync"/> checks each job against the current time and
/// dispatches the ones that are due. <see cref="CadenceHostedService"/> drives the ticks in production; tests can
/// call <see cref="TickAsync"/> directly with a controllable <see cref="TimeProvider"/>.
/// </summary>
public sealed class CadenceScheduler : IJobScheduler, IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, JobEntry> _jobs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, Task> _running = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly SchedulerOptions _options;
    private readonly IJobStateStore _store;
    private readonly IOccurrenceGate _gate;
    private readonly ISchedulerListener[] _listeners;
    private readonly SemaphoreSlim? _throttle;
    private int _ticking;

    public CadenceScheduler(
        IServiceScopeFactory scopes,
        IOptions<SchedulerOptions> options,
        IJobStateStore store,
        IOccurrenceGate gate,
        IEnumerable<ISchedulerListener> listeners,
        ILogger<CadenceScheduler> logger,
        TimeProvider timeProvider)
        : this(scopes, options, store, gate, listeners, logger, timeProvider, [])
    {
    }

    internal CadenceScheduler(
        IServiceScopeFactory scopes,
        IOptions<SchedulerOptions> options,
        IJobStateStore store,
        IOccurrenceGate gate,
        IEnumerable<ISchedulerListener> listeners,
        ILogger<CadenceScheduler> logger,
        TimeProvider timeProvider,
        IEnumerable<JobDefinition> definitions)
    {
        _scopes = scopes;
        _options = options.Value;
        _store = store;
        _gate = gate;
        _listeners = listeners.ToArray();
        _log = logger;
        _time = timeProvider;

        if (_options.TickInterval < TimeSpan.FromMilliseconds(10))
            throw new ArgumentOutOfRangeException(nameof(options), "TickInterval must be at least 10 ms.");
        if (_options.MaxConcurrentJobs < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxConcurrentJobs cannot be negative.");
        if (_options.MaxConcurrentJobs > 0)
            _throttle = new SemaphoreSlim(_options.MaxConcurrentJobs, _options.MaxConcurrentJobs);

        foreach (var def in definitions)
        {
            if (_jobs.ContainsKey(def.Name))
                throw new InvalidOperationException($"A job named '{def.Name}' is already registered.");
            var schedule = def.ScheduleFactory(def.Options.TimeZone ?? _options.DefaultTimeZone);
            Schedule(def.Name, schedule, def.Invoker, def.Options);
        }
    }

    public TimeZoneInfo DefaultTimeZone => _options.DefaultTimeZone;

    internal TimeSpan TickInterval => _options.TickInterval;

    internal bool AlignTicks => _options.AlignTicks;

    // ---- runtime API ----------------------------------------------------------------------------------

    public void Schedule(string name, ISchedule schedule, JobInvoker job, JobOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(job);

        var entry = new JobEntry(name, schedule, job, (options ?? new JobOptions()).Clone(), _time.GetUtcNow());
        _jobs.AddOrUpdate(name, entry, (_, old) =>
        {
            lock (old.Gate) old.Removed = true;
            return entry;
        });
        _log.LogInformation("Scheduled job {Job} ({Schedule})", name, schedule);
    }

    public void Schedule<TJob>(string name, ISchedule schedule, JobOptions? options = null)
        where TJob : class, IScheduledJob =>
        Schedule(name, schedule, JobInvokers.Create<TJob>(), options);

    public bool Unschedule(string name)
    {
        if (!_jobs.TryRemove(name, out var entry)) return false;
        lock (entry.Gate) entry.Removed = true;
        _log.LogInformation("Unscheduled job {Job}", name);
        return true;
    }

    public bool Pause(string name)
    {
        if (!_jobs.TryGetValue(name, out var entry)) return false;
        lock (entry.Gate) entry.Paused = true;
        return true;
    }

    public bool Resume(string name)
    {
        if (!_jobs.TryGetValue(name, out var entry)) return false;
        lock (entry.Gate)
        {
            if (!entry.Paused) return true;
            entry.Paused = false;
            if (entry.Initialized) entry.NextDue = entry.Schedule.GetNextOccurrence(AnchorFor(entry.Schedule, _time.GetUtcNow()));
        }
        return true;
    }

    public bool Trigger(string name)
    {
        if (!_jobs.TryGetValue(name, out var entry)) return false;
        lock (entry.Gate) entry.TriggerRequested = true;
        return true;
    }

    public JobInfo? GetJob(string name) => _jobs.TryGetValue(name, out var e) ? Snapshot(e) : null;

    public IReadOnlyList<JobInfo> GetJobs() =>
        _jobs.Values.Select(Snapshot).OrderBy(j => j.Name, StringComparer.Ordinal).ToList();

    // ---- tick -----------------------------------------------------------------------------------------

    /// <summary>Checks every job against the current time and dispatches due runs. Overlapping calls are ignored.</summary>
    public async Task TickAsync(CancellationToken cancellationToken = default)
    {
        if (_stopping.IsCancellationRequested) return;
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            DateTimeOffset now = _time.GetUtcNow();
            foreach (var entry in _jobs.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (!entry.Initialized) await InitializeAsync(entry, cancellationToken).ConfigureAwait(false);
                    await EvaluateAsync(entry, now).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogError(ex, "Failed to evaluate job {Job}", entry.Name);
                }
            }
        }
        finally
        {
            Volatile.Write(ref _ticking, 0);
        }
    }

    private async ValueTask InitializeAsync(JobEntry entry, CancellationToken ct)
    {
        var stored = await _store.LoadAsync(entry.Name, ct).ConfigureAwait(false);
        lock (entry.Gate)
        {
            if (entry.Initialized) return;
            entry.State = stored ?? new JobState(entry.Name);
            DateTimeOffset anchor = stored?.LastScheduledFor ?? AnchorFor(entry.Schedule, entry.RegisteredAt);
            entry.NextDue = entry.Schedule.GetNextOccurrence(anchor);
            entry.Initialized = true;
        }
        _log.LogDebug("Job {Job} initialized; next due {NextDue}", entry.Name, entry.NextDue);
    }

    // One-shots registered after their time should still fire.
    private static DateTimeOffset AnchorFor(ISchedule schedule, DateTimeOffset now) =>
        schedule is OneShotSchedule ? DateTimeOffset.MinValue : now;

    private async ValueTask EvaluateAsync(JobEntry entry, DateTimeOffset now)
    {
        List<Occurrence>? batch = null;
        List<(DateTimeOffset At, SkipReason Reason)>? skipped = null;
        JobState? stateToSave = null;
        bool exhausted;

        lock (entry.Gate)
        {
            if (entry.Removed || !entry.Initialized) return;

            if (entry.TriggerRequested)
            {
                entry.TriggerRequested = false;
                (batch ??= []).Add(new Occurrence(now, 0, Manual: true));
            }

            if (!entry.Paused && entry.NextDue is { } due && due <= now)
            {
                var dues = CollectDue(entry, due, now);
                var latest = dues[^1];
                var missed = dues.Count - 1;

                switch (entry.Options.MisfirePolicy)
                {
                    case MisfirePolicy.FireAll:
                        foreach (var d in dues) (batch ??= []).Add(new Occurrence(d, 0, Manual: false));
                        break;

                    case MisfirePolicy.Skip:
                        skipped = [];
                        for (var i = 0; i < missed; i++) skipped.Add((dues[i], SkipReason.Misfire));
                        if (now - latest <= entry.Options.MisfireThreshold)
                            (batch ??= []).Add(new Occurrence(latest, missed, Manual: false));
                        else
                            skipped.Add((latest, SkipReason.Misfire));
                        break;

                    default:
                        (batch ??= []).Add(new Occurrence(latest, missed, Manual: false));
                        break;
                }

                entry.State = entry.State with { LastScheduledFor = latest };
                stateToSave = entry.State;
            }

            if (batch is { Count: > 0 })
            {
                if (entry.Options.Concurrency == ConcurrencyPolicy.SkipIfRunning && entry.Running > 0)
                {
                    skipped ??= [];
                    skipped.AddRange(batch.Select(o => (o.ScheduledFor, SkipReason.AlreadyRunning)));
                    batch = null;
                }
                else
                {
                    entry.Running++;
                }
            }

            exhausted = entry.NextDue is null && !entry.Paused && !entry.TriggerRequested;
            if (exhausted) entry.Removed = true;
        }

        if (exhausted && _jobs.TryRemove(new KeyValuePair<string, JobEntry>(entry.Name, entry)))
            _log.LogInformation("Job {Job} has no further occurrences and was removed", entry.Name);

        if (stateToSave is not null) await SaveStateAsync(stateToSave).ConfigureAwait(false);

        if (skipped is not null)
        {
            foreach (var (at, reason) in skipped)
            {
                _log.LogWarning("Job {Job} skipped occurrence {ScheduledFor}: {Reason}", entry.Name, at, reason);
                await NotifyAsync(l => l.OnOccurrenceSkippedAsync(entry.Name, at, reason)).ConfigureAwait(false);
            }
        }

        if (batch is not null) Dispatch(entry, batch);
    }

    private List<DateTimeOffset> CollectDue(JobEntry entry, DateTimeOffset due, DateTimeOffset now)
    {
        var cap = Math.Max(1, _options.MaxCatchUpOccurrences);
        var dues = new List<DateTimeOffset>();
        DateTimeOffset? cursor = due;

        while (cursor is { } c && c <= now)
        {
            if (dues.Count == cap)
            {
                _log.LogWarning("Job {Job}: more than {Cap} missed occurrences; older ones are dropped", entry.Name, cap);
                cursor = entry.Schedule.GetNextOccurrence(now);
                break;
            }
            dues.Add(c);
            cursor = entry.Schedule.GetNextOccurrence(c);
        }

        entry.NextDue = cursor;
        return dues;
    }

    // ---- execution ------------------------------------------------------------------------------------

    private void Dispatch(JobEntry entry, List<Occurrence> batch)
    {
        var id = Guid.NewGuid();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopping = _stopping.Token;

        var task = Task.Run(async () =>
        {
            await start.Task.ConfigureAwait(false);
            try
            {
                foreach (var occurrence in batch.TakeWhile(occurrence => !stopping.IsCancellationRequested))
                {
                    if (!occurrence.Manual &&
                        !await TryClaimAsync(entry.Name, occurrence.ScheduledFor, stopping).ConfigureAwait(false))
                    {
                        await NotifyAsync(l => l.OnOccurrenceSkippedAsync(entry.Name, occurrence.ScheduledFor, SkipReason.NotClaimed))
                            .ConfigureAwait(false);
                        continue;
                    }

                    await ExecuteOccurrenceAsync(entry, occurrence, stopping).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Unexpected error while running job {Job}", entry.Name);
            }
            finally
            {
                lock (entry.Gate) entry.Running--;
                _running.TryRemove(id, out _);
            }
        }, stopping);

        _running[id] = task;
        start.SetResult();
    }

    private async ValueTask<bool> TryClaimAsync(string job, DateTimeOffset scheduledFor, CancellationToken ct)
    {
        try
        {
            return await _gate.TryClaimAsync(job, scheduledFor, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "Occurrence gate failed for job {Job} at {ScheduledFor}; not running", job, scheduledFor);
            return false;
        }
    }

    private async Task ExecuteOccurrenceAsync(JobEntry entry, Occurrence occurrence, CancellationToken stopping)
    {
        var maxAttempts = Math.Max(0, entry.Options.MaxRetries) + 1;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            if (_throttle is not null)
            {
                try { await _throttle.WaitAsync(stopping).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }

            bool retry;
            try
            {
                retry = await RunAttemptAsync(entry, occurrence, attempt, attempt < maxAttempts, stopping).ConfigureAwait(false);
            }
            finally
            {
                _throttle?.Release();
            }

            if (!retry) return;

            if (entry.Options.RetryDelay > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(entry.Options.RetryDelay, _time, stopping).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    /// <returns>True when the attempt failed and should be retried.</returns>
    private async Task<bool> RunAttemptAsync(
        JobEntry entry, Occurrence occurrence, int attempt, bool canRetry, CancellationToken stopping)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var startedAt = _time.GetUtcNow();
        var startTimestamp = _time.GetTimestamp();
        var ctx = new JobContext(entry.Name, occurrence.ScheduledFor, startedAt, attempt,
            occurrence.Missed, occurrence.Manual, scope.ServiceProvider);

        TimeSpan? timeout = entry.Options.Timeout is { } t && t > TimeSpan.Zero ? t : null;
        using var timeoutCts = timeout is { } to ? new CancellationTokenSource(to, _time) : null;
        using var linked = timeoutCts is null
            ? CancellationTokenSource.CreateLinkedTokenSource(stopping)
            : CancellationTokenSource.CreateLinkedTokenSource(stopping, timeoutCts.Token);

        UpdateState(entry, s => s with { LastStartedAt = startedAt });
        await NotifyAsync(l => l.OnJobStartingAsync(ctx)).ConfigureAwait(false);
        _log.LogDebug("Job {Job} starting (scheduled {ScheduledFor}, attempt {Attempt})", entry.Name, occurrence.ScheduledFor, attempt);

        JobOutcome outcome;
        Exception? error = null;
        try
        {
            await entry.Invoker(ctx, linked.Token).ConfigureAwait(false);
            outcome = JobOutcome.Succeeded;
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            outcome = JobOutcome.Canceled;
        }
        catch (OperationCanceledException ex) when (timeoutCts?.IsCancellationRequested == true)
        {
            outcome = JobOutcome.TimedOut;
            error = new TimeoutException($"Job '{entry.Name}' exceeded its timeout of {timeout}.", ex);
        }
        catch (Exception ex)
        {
            outcome = JobOutcome.Failed;
            error = ex;
        }

        var duration = _time.GetElapsedTime(startTimestamp);
        var finishedAt = _time.GetUtcNow();
        var willRetry = error is not null && canRetry;

        JobState state = UpdateState(entry, s => s with
        {
            LastFinishedAt = finishedAt,
            LastOutcome = outcome,
            LastError = error?.Message,
        });
        await SaveStateAsync(state).ConfigureAwait(false);

        switch (outcome)
        {
            case JobOutcome.Succeeded:
                _log.LogInformation("Job {Job} succeeded in {Duration} ms", entry.Name, (long)duration.TotalMilliseconds);
                await NotifyAsync(l => l.OnJobCompletedAsync(ctx, duration)).ConfigureAwait(false);
                break;
            case JobOutcome.Canceled:
                _log.LogInformation("Job {Job} was cancelled by shutdown", entry.Name);
                break;
            default:
                _log.LogError(error, "Job {Job} {Outcome} on attempt {Attempt}{Retry}", entry.Name, outcome, attempt,
                    willRetry ? "; retrying" : string.Empty);
                await NotifyAsync(l => l.OnJobFailedAsync(ctx, error!, willRetry)).ConfigureAwait(false);
                break;
        }

        return willRetry;
    }

    // ---- shutdown -------------------------------------------------------------------------------------

    /// <summary>Stops ticking, cancels running jobs and waits up to <see cref="SchedulerOptions.ShutdownTimeout"/>.</summary>
    public async Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        if (!_stopping.IsCancellationRequested) await _stopping.CancelAsync().ConfigureAwait(false);

        Task[] pending = _running.Values.ToArray();
        if (pending.Length == 0) return;

        try
        {
            await Task.WhenAll(pending).WaitAsync(_options.ShutdownTimeout, _time, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _log.LogWarning("{Count} job run(s) did not stop within {Timeout}", _running.Count, _options.ShutdownTimeout);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Completes when no job runs are in flight.</summary>
    public async Task WaitForIdleAsync(CancellationToken cancellationToken = default)
    {
        while (!_running.IsEmpty)
            await Task.WhenAll(_running.Values.ToArray()).WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await ShutdownAsync().ConfigureAwait(false);
        _stopping.Dispose();
        _throttle?.Dispose();
    }

    // ---- helpers --------------------------------------------------------------------------------------

    private static JobState UpdateState(JobEntry entry, Func<JobState, JobState> update)
    {
        lock (entry.Gate) return entry.State = update(entry.State);
    }

    private async ValueTask SaveStateAsync(JobState state)
    {
        try
        {
            await _store.SaveAsync(state, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Failed to persist state for job {Job}", state.JobName);
        }
    }

    private async ValueTask NotifyAsync(Func<ISchedulerListener, ValueTask> call)
    {
        foreach (var listener in _listeners)
        {
            try
            {
                await call(listener).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Scheduler listener {Listener} threw", listener.GetType().Name);
            }
        }
    }

    private static JobInfo Snapshot(JobEntry e)
    {
        lock (e.Gate)
        {
            return new JobInfo(e.Name, e.Schedule.ToString() ?? e.Schedule.GetType().Name, e.NextDue, e.Paused,
                e.Running > 0, e.State.LastScheduledFor, e.State.LastStartedAt, e.State.LastFinishedAt,
                e.State.LastOutcome, e.State.LastError);
        }
    }

    private readonly record struct Occurrence(DateTimeOffset ScheduledFor, int Missed, bool Manual);

    private sealed class JobEntry(string name, ISchedule schedule, JobInvoker invoker, JobOptions options, DateTimeOffset registeredAt)
    {
        public object Gate { get; } = new();
        public string Name { get; } = name;
        public ISchedule Schedule { get; } = schedule;
        public JobInvoker Invoker { get; } = invoker;
        public JobOptions Options { get; } = options;
        public DateTimeOffset RegisteredAt { get; } = registeredAt;
        public JobState State { get; set; } = new(name);
        public DateTimeOffset? NextDue { get; set; }
        public bool Initialized { get; set; }
        public bool Paused { get; set; } = options.StartPaused;
        public bool Removed { get; set; }
        public bool TriggerRequested { get; set; }
        public int Running { get; set; }
    }
}
