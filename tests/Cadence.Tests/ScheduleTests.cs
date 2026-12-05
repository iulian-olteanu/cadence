using Cadence.Schedules;

namespace Cadence.Tests;

public class ScheduleTests
{
    [Fact]
    public void Interval_is_aligned_to_anchor()
    {
        var s = new IntervalSchedule(TimeSpan.FromMinutes(5));
        var t = new DateTimeOffset(2026, 12, 5, 10, 7, 13, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 10, 10, 0, TimeSpan.Zero), s.GetNextOccurrence(t));
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 10, 15, 0, TimeSpan.Zero),
            s.GetNextOccurrence(new DateTimeOffset(2026, 12, 5, 10, 10, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Interval_before_anchor_returns_anchor()
    {
        var anchor = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var s = new IntervalSchedule(TimeSpan.FromHours(1), anchor);
        Assert.Equal(anchor, s.GetNextOccurrence(anchor.AddDays(-3)));
    }

    [Fact]
    public void One_shot_fires_once()
    {
        var at = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        var s = new OneShotSchedule(at);
        Assert.Equal(at, s.GetNextOccurrence(at.AddHours(-1)));
        Assert.Null(s.GetNextOccurrence(at));
    }
}
