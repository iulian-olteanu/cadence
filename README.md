# Cadence

Proprietary scheduling library for .NET 10+.

| Package | Purpose | Dependencies |
|---|---|---|
| `Cadence.Core` | Cron parser (`CronExpression`), `ISchedule` + `CronSchedule` / `IntervalSchedule` / `OneShotSchedule` | none |
| `Cadence.Hosting` | Tick-driven engine (`CadenceScheduler`) + `BackgroundService` + DI | `Microsoft.Extensions.Hosting.Abstractions`, `Microsoft.Extensions.Options` |

## How it works

`CadenceHostedService` runs a `PeriodicTimer` (default 1 s, aligned to whole ticks). Every tick calls
`CadenceScheduler.TickAsync()`, which for each job:

1. initializes it on first sight (loads `JobState` from `IJobStateStore`, computes `NextDue`);
2. checks for a pending manual trigger;
3. if `NextDue <= now`, collects every due occurrence and applies the job's `MisfirePolicy`;
4. applies `ConcurrencyPolicy`, persists `LastScheduledFor`, and dispatches the run(s) off the tick thread;
5. removes jobs whose schedule is exhausted (one-shots).

Each run gets a fresh DI scope, an optional per-attempt timeout, retries, the global concurrency cap, and the
`IOccurrenceGate` check (for multi-replica deployments). Ticks never overlap and never block on job execution.

## Usage

```csharp
builder.Services
    .AddCadence(o =>
    {
        o.TickInterval = TimeSpan.FromSeconds(1);
        o.DefaultTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Brussels");
        o.MaxConcurrentJobs = 4;
    })
    .AddJob<InvoiceExportJob>("invoice-export", "0 2 * * MON-FRI", job =>
    {
        job.Timeout = TimeSpan.FromMinutes(10);
        job.MaxRetries = 2;
        job.MisfirePolicy = MisfirePolicy.FireOnce;
    })
    .AddJob("heartbeat", "*/15 * * * * *", async (ctx, ct) =>
    {
        var http = ctx.Services.GetRequiredService<IHttpClientFactory>().CreateClient();
        await http.GetAsync("https://status.internal/ping", ct);
    })
    .AddJob("cache-warm", new IntervalSchedule(TimeSpan.FromMinutes(5)), (ctx, ct) => Task.CompletedTask);

public sealed class InvoiceExportJob(AppDbContext db, ILogger<InvoiceExportJob> log) : IScheduledJob
{
    public async Task ExecuteAsync(JobContext ctx, CancellationToken ct)
    {
        log.LogInformation("Export for {Slot} (missed {Missed})", ctx.ScheduledFor, ctx.MissedOccurrences);
        // ...
    }
}
```

Runtime control via `IJobScheduler`:

```csharp
scheduler.Schedule("tenant-42-sync", "*/5 * * * *", SyncTenantAsync, o => o.TimeZone = tz);
scheduler.ScheduleOnce("send-reminder", dueAt, SendReminderAsync);   // fires immediately if dueAt is past
scheduler.Pause("invoice-export");
scheduler.Resume("invoice-export");                                  // no replay of paused slots
scheduler.Trigger("invoice-export");                                 // runs next tick, schedule unchanged
scheduler.Unschedule("tenant-42-sync");
IReadOnlyList<JobInfo> jobs = scheduler.GetJobs();                   // NextDue, IsRunning, LastOutcome, LastError...
```

Standalone parser:

```csharp
var cron = CronExpression.Parse("0 9 * * MON#1");                    // first Monday, 09:00
DateTimeOffset? next = cron.GetNextOccurrence(DateTimeOffset.UtcNow, tz);
IEnumerable<DateTimeOffset> slots = cron.GetOccurrences(from, to, tz);
```

## Cron syntax

`[second] minute hour day-of-month month day-of-week`. 5 fields = minute precision, 6 = with seconds
(`CronFormat.Auto` picks by count; `Standard` / `IncludeSeconds` enforce it).

| Field | Values | Special |
|---|---|---|
| second | 0–59 | |
| minute | 0–59 | |
| hour | 0–23 | |
| day-of-month | 1–31 | `?` `L` `L-n` `LW` `nW` |
| month | 1–12, `JAN`–`DEC` | |
| day-of-week | 0–7 (0 and 7 = Sunday), `SUN`–`SAT` | `?` `nL` (last weekday n) `n#k` (k-th weekday n) |

All fields: `*`, lists `1,5,9`, ranges `1-5`, steps `*/15`, `10-40/5`, `5/20` (= 5..max every 20), and
wrap-around ranges `22-2`, `FRI-MON`. Case-insensitive. `L`/`W`/`#` forms must be the only item in their field.

Macros: `@yearly` `@annually` `@monthly` `@weekly` `@daily` `@midnight` `@hourly` `@every_minute` `@every_second`.

**Day-of-month + day-of-week:** if both are restricted (neither `*` nor `?`), a day matches when *either*
matches (POSIX/Vixie). `0 0 13 * 5` = every 13th *and* every Friday. Use `?` in one field for AND-free intent.

## Semantics worth knowing

**Time zones / DST** (verified against Europe/Bucharest transitions in the tests):
- Spring forward: a wall time inside the gap fires at the first valid instant after it (`30 3 * * *` → 04:00).
- Fall back: fixed-hour jobs fire once (first pass). Jobs whose hour field is an interval (`*` or contains `/`)
  fire in both passes, so `0 * * * *` stays exactly hourly in UTC.

**Misfires** (`JobOptions.MisfirePolicy`): a misfire is any occurrence that passed without running — host down
(with a persistent `IJobStateStore`), long GC pause, paused clock.
- `FireOnce` (default): run once for the latest missed slot; `ctx.MissedOccurrences` has the count.
- `Skip`: run only if the latest slot is within `MisfireThreshold` (default 5 s); otherwise skip and notify.
- `FireAll`: replay each missed slot sequentially, capped at `SchedulerOptions.MaxCatchUpOccurrences`.

**Concurrency** (`JobOptions.Concurrency`): `SkipIfRunning` (default) or `Allow`. `SchedulerOptions.MaxConcurrentJobs`
caps all jobs together. Replacing a job by name doesn't wait for the old instance's in-flight run.

**Shutdown:** stopping the host cancels job tokens, then waits up to `ShutdownTimeout` (default 30 s).
Cancelled runs are recorded as `JobOutcome.Canceled`.

**Precision:** a job due at T runs within one tick after T. Lower `TickInterval` (minimum 10 ms) for tighter timing.

## Extension points

| Interface | Default | Replace with |
|---|---|---|
| `IJobStateStore` | `InMemoryJobStateStore` | `.UseStateStore<SqlJobStateStore>()`: lets misfire handling survive restarts |
| `IOccurrenceGate` | `AlwaysClaimOccurrenceGate` | `.UseOccurrenceGate<SqlOccurrenceGate>()`: one run per slot across replicas |
| `ISchedulerListener` | none | `.AddListener<MetricsListener>()`: start/complete/fail/skip hooks |
| `TimeProvider` | `TimeProvider.System` | register your own before `AddCadence()` (tests) |

Occurrence gate for Kubernetes replicas (SQL Server). The unique key makes the claim atomic:

```sql
CREATE TABLE scheduler.Occurrences (
    JobName      nvarchar(200)  NOT NULL,
    ScheduledFor datetimeoffset NOT NULL,
    ClaimedBy    nvarchar(200)  NOT NULL,
    ClaimedAt    datetimeoffset NOT NULL DEFAULT SYSDATETIMEOFFSET(),
    CONSTRAINT PK_Occurrences PRIMARY KEY (JobName, ScheduledFor));
```

```csharp
public sealed class SqlOccurrenceGate(IDbConnectionFactory db) : IOccurrenceGate
{
    public async ValueTask<bool> TryClaimAsync(string job, DateTimeOffset at, CancellationToken ct)
    {
        try
        {
            await using var conn = await db.OpenAsync(ct);
            await conn.ExecuteAsync(
                "INSERT scheduler.Occurrences (JobName, ScheduledFor, ClaimedBy) VALUES (@job, @at, @host)",
                new { job, at, host = Environment.MachineName });
            return true;
        }
        catch (SqlException ex) when (ex.Number is 2627 or 2601) { return false; } // duplicate key
    }
}
```

Manual triggers skip the gate. All replicas compute the same slots, so claims line up as long as the replicas
run the same schedule and time zone.

## Testing your jobs

Drive the engine directly. No host or real clock is needed:

```csharp
var time = new MyManualTimeProvider(start);           // override GetUtcNow()
services.AddSingleton<TimeProvider>(time);
services.AddCadence().AddJob(...);
var scheduler = sp.GetRequiredService<CadenceScheduler>();

time.Advance(TimeSpan.FromMinutes(1));
await scheduler.TickAsync();
await scheduler.WaitForIdleAsync();
```

See `tests/Cadence.Tests` for the full pattern.

## Build

```
dotnet build
dotnet test
dotnet pack -c Release      # Cadence.Core + Cadence.Hosting .nupkg
```
