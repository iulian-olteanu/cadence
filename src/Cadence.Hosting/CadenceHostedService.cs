using Cadence.Hosting.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Cadence.Hosting;

/// <summary>Drives <see cref="CadenceScheduler.TickAsync"/> on a fixed <see cref="SchedulerOptions.TickInterval"/>.</summary>
public sealed class CadenceHostedService(
    CadenceScheduler scheduler,
    TimeProvider timeProvider,
    ILogger<CadenceHostedService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = scheduler.TickInterval;
        logger.LogInformation("Cadence scheduler started (tick {Interval})", interval);

        try
        {
            if (scheduler.AlignTicks)
            {
                var remainder = timeProvider.GetUtcNow().UtcTicks % interval.Ticks;
                if (remainder != 0)
                    await Task.Delay(TimeSpan.FromTicks(interval.Ticks - remainder), timeProvider, stoppingToken).ConfigureAwait(false);
            }

            using var timer = new PeriodicTimer(interval, timeProvider);
            do
            {
                try
                {
                    await scheduler.TickAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Scheduler tick failed");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        await scheduler.ShutdownAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Cadence scheduler stopped");
    }
}
