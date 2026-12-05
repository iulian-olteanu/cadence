namespace Cadence.Schedules.Abstractions;

/// <summary>Something that produces a sequence of instants. Implementations must be thread-safe.</summary>
public interface ISchedule
{
    /// <summary>The first occurrence strictly after <paramref name="after"/>, or null when exhausted.</summary>
    DateTimeOffset? GetNextOccurrence(DateTimeOffset after);
}