using Cadence.Schedules.Abstractions;

namespace Cadence.Schedules;

/// <summary>A cron expression evaluated in a time zone.</summary>
public sealed class CronSchedule(CronExpression expression, TimeZoneInfo? timeZone = null) : ISchedule
{
    public CronExpression Expression { get; } = expression ?? throw new ArgumentNullException(nameof(expression));

    public TimeZoneInfo TimeZone { get; } = timeZone ?? TimeZoneInfo.Utc;

    public static CronSchedule Parse(string expression, TimeZoneInfo? timeZone = null, CronFormat format = CronFormat.Auto) =>
        new(CronExpression.Parse(expression, format), timeZone);

    public DateTimeOffset? GetNextOccurrence(DateTimeOffset after) =>
        Expression.GetNextOccurrence(after, TimeZone, inclusive: false);

    public override string ToString() => $"cron '{Expression}' ({TimeZone.Id})";
}