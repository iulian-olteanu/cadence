using Cadence.Schedules.Abstractions;

namespace Cadence.Schedules;

/// <summary>
/// Fires once at <see cref="At"/>. When registered with a scheduler after <see cref="At"/> has passed,
/// it fires on the next tick.
/// </summary>
public sealed class OneShotSchedule(DateTimeOffset at) : ISchedule
{
    public DateTimeOffset At { get; } = at;

    public DateTimeOffset? GetNextOccurrence(DateTimeOffset after) => after < At ? At : null;

    public override string ToString() => $"once at {At:O}";
}