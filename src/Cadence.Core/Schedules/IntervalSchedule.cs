using Cadence.Schedules.Abstractions;

namespace Cadence.Schedules;

/// <summary>Fixed interval, aligned to <see cref="Anchor"/> (Unix epoch by default).</summary>
public sealed class IntervalSchedule : ISchedule
{
    public IntervalSchedule(TimeSpan interval, DateTimeOffset? anchor = null)
    {
        if (interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval), "Interval must be positive.");
        Interval = interval;
        Anchor = anchor ?? DateTimeOffset.UnixEpoch;
    }

    public TimeSpan Interval { get; }

    public DateTimeOffset Anchor { get; }

    public DateTimeOffset? GetNextOccurrence(DateTimeOffset after)
    {
        if (after < Anchor) return Anchor;
        long periods = ((after - Anchor).Ticks / Interval.Ticks) + 1;
        long ticks = Anchor.UtcTicks + (periods * Interval.Ticks);
        return ticks > DateTimeOffset.MaxValue.UtcTicks ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
    }

    public override string ToString() => $"every {Interval}";
}