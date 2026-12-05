using System.Globalization;

namespace Cadence.Tests;

public class CronExpressionTests
{
    private static DateTimeOffset Utc(int y, int mo, int d, int h = 0, int mi = 0, int s = 0) =>
        new(y, mo, d, h, mi, s, TimeSpan.Zero);

    private static DateTimeOffset? Next(string cron, DateTimeOffset from, TimeZoneInfo? zone = null, bool inclusive = false) =>
        CronExpression.Parse(cron).GetNextOccurrence(from, zone, inclusive);

    [Theory]
    [InlineData("")]
    [InlineData("* * * *")]
    [InlineData("* * * * * * *")]
    [InlineData("60 * * * *")]
    [InlineData("* 24 * * *")]
    [InlineData("* * 0 * *")]
    [InlineData("* * 32 * *")]
    [InlineData("* * * 13 *")]
    [InlineData("* * * * 8")]
    [InlineData("*/0 * * * *")]
    [InlineData("*/61 * * * *")]
    [InlineData("a * * * *")]
    [InlineData("1,,2 * * * *")]
    [InlineData("5- * * * *")]
    [InlineData("? * * * *")]
    [InlineData("* * 1L * *")]
    [InlineData("* * * * L")]
    [InlineData("* * * * 1#6")]
    [InlineData("* * * * 1#0")]
    [InlineData("* * L-31 * *")]
    [InlineData("@reboot")]
    [InlineData("* * * FOO *")]
    public void Rejects_invalid_expressions(string cron)
    {
        Assert.Throws<CronFormatException>(() => CronExpression.Parse(cron));
        Assert.False(CronExpression.TryParse(cron, out _));
    }

    [Fact]
    public void Format_is_enforced()
    {
        Assert.Throws<CronFormatException>(() => CronExpression.Parse("* * * * * *", CronFormat.Standard));
        Assert.Throws<CronFormatException>(() => CronExpression.Parse("* * * * *", CronFormat.IncludeSeconds));
        Assert.True(CronExpression.Parse("* * * * * *").IncludesSeconds);
        Assert.False(CronExpression.Parse("* * * * *").IncludesSeconds);
    }

    [Theory]
    [InlineData("*/15 * * * *", "2026-12-05T10:07:30Z", "2026-12-05T10:15:00Z")]
    [InlineData("0 9 * * MON-FRI", "2026-12-04T10:00:00Z", "2026-12-07T09:00:00Z")]
    [InlineData("*/10 * * * * *", "2026-12-05T10:00:05Z", "2026-12-05T10:00:10Z")]
    [InlineData("30 2 * * *", "2026-12-05T02:30:00Z", "2026-12-06T02:30:00Z")]
    [InlineData("0 0 1 1 *", "2026-12-05T00:00:00Z", "2027-01-01T00:00:00Z")]
    [InlineData("0 0 L * *", "2027-02-10T00:00:00Z", "2027-02-28T00:00:00Z")]
    [InlineData("0 0 L * *", "2028-02-10T00:00:00Z", "2028-02-29T00:00:00Z")]
    [InlineData("0 0 L-2 * *", "2027-01-01T00:00:00Z", "2027-01-29T00:00:00Z")]
    [InlineData("0 0 LW * *", "2026-10-01T00:00:00Z", "2026-10-30T00:00:00Z")]
    [InlineData("0 0 15W * *", "2026-08-01T00:00:00Z", "2026-08-14T00:00:00Z")]
    [InlineData("0 0 1W * *", "2026-07-31T12:00:00Z", "2026-08-03T00:00:00Z")]
    [InlineData("0 0 31W * *", "2027-01-01T00:00:00Z", "2027-01-29T00:00:00Z")]
    [InlineData("0 0 1W * *", "2026-01-31T12:00:00Z", "2026-02-02T00:00:00Z")]
    [InlineData("0 0 * * 5L", "2026-12-01T00:00:00Z", "2026-12-25T00:00:00Z")]
    [InlineData("0 0 * * FRIL", "2026-12-01T00:00:00Z", "2026-12-25T00:00:00Z")]
    [InlineData("0 0 * * 1#2", "2026-12-01T00:00:00Z", "2026-12-14T00:00:00Z")]
    [InlineData("0 0 13 * 5", "2026-12-01T00:00:00Z", "2026-12-04T00:00:00Z")] // DOM OR DOW
    [InlineData("0 0 13 * ?", "2026-12-01T00:00:00Z", "2026-12-13T00:00:00Z")]
    [InlineData("0 0 * * 7", "2026-12-01T00:00:00Z", "2026-12-06T00:00:00Z")] // 7 == Sunday
    [InlineData("0 0 * * 5-7", "2026-12-05T01:00:00Z", "2026-12-06T00:00:00Z")]
    [InlineData("0 0 * * SAT-MON", "2026-12-06T01:00:00Z", "2026-12-07T00:00:00Z")]
    [InlineData("0 22-2 * * *", "2026-12-05T02:30:00Z", "2026-12-05T22:00:00Z")]
    [InlineData("0 22-2/2 * * *", "2026-12-05T22:30:00Z", "2026-12-06T00:00:00Z")]
    [InlineData("0 0 29 2 *", "2026-03-01T00:00:00Z", "2028-02-29T00:00:00Z")]
    [InlineData("@hourly", "2026-12-05T10:00:00Z", "2026-12-05T11:00:00Z")]
    [InlineData("@weekly", "2026-12-05T10:00:00Z", "2026-12-06T00:00:00Z")]
    [InlineData("@every_second", "2026-12-05T10:00:00.250Z", "2026-12-05T10:00:01Z")]
    [InlineData("0 12 * jan,Jul *", "2026-12-05T10:00:00Z", "2027-01-01T12:00:00Z")]
    [InlineData("5/20 * * * *", "2026-12-05T10:26:00Z", "2026-12-05T10:45:00Z")]
    public void Next_occurrence_utc(string cron, string from, string expected)
    {
        Assert.Equal(DateTimeOffset.Parse(expected, CultureInfo.InvariantCulture), Next(cron, DateTimeOffset.Parse(from, CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void Inclusive_returns_from_when_it_matches()
    {
        var at = Utc(2026, 12, 5, 10, 15);
        Assert.Equal(at, Next("*/15 * * * *", at, inclusive: true));
        Assert.Equal(at.AddMinutes(15), Next("*/15 * * * *", at));
    }

    [Fact]
    public void Impossible_expression_returns_null()
    {
        Assert.Null(Next("0 0 30 2 *", Utc(2026, 1, 1)));
        Assert.Null(Next("0 0 31 4,6,9,11 *", Utc(2026, 1, 1)));
    }

    [Fact]
    public void Utc_datetime_overload_requires_utc_kind()
    {
        var cron = CronExpression.Parse("0 * * * *");
        Assert.Equal(new DateTime(2026, 12, 5, 11, 0, 0, DateTimeKind.Utc),
            cron.GetNextOccurrence(new DateTime(2026, 12, 5, 10, 30, 0, DateTimeKind.Utc)));
        Assert.Throws<ArgumentException>(() => cron.GetNextOccurrence(new DateTime(2026, 12, 5, 10, 30, 0)));
    }

    [Fact]
    public void Enumerates_range()
    {
        var list = CronExpression.Parse("0 */6 * * *")
            .GetOccurrences(Utc(2026, 12, 5), Utc(2026, 12, 6)).ToList();
        Assert.Equal(new[] { Utc(2026, 12, 5, 0), Utc(2026, 12, 5, 6), Utc(2026, 12, 5, 12), Utc(2026, 12, 5, 18) }, list);
    }

    [Fact]
    public void Equality_is_semantic()
    {
        Assert.True(CronExpression.Parse("0 0 * * MON") == CronExpression.Parse("0 0 * * 1"));
        Assert.True(CronExpression.Parse("0 0 * * 0") == CronExpression.Parse("0 0 * * 7"));
        Assert.False(CronExpression.Parse("0 0 * * 1") == CronExpression.Parse("0 0 * * 2"));
    }

    // ---- time zones ------------------------------------------------------------------------------------

    private static readonly TimeZoneInfo Bucharest = TimeZoneInfo.FindSystemTimeZoneById("Europe/Bucharest");

    [Fact]
    public void Evaluates_in_time_zone()
    {
        // 09:00 Bucharest in winter = 07:00Z
        var next = Next("0 9 * * *", Utc(2026, 12, 5, 8), Bucharest);
        Assert.Equal(Utc(2026, 12, 6, 7), next);
        Assert.Equal(TimeSpan.FromHours(2), next!.Value.Offset);
    }

    [Fact]
    public void Spring_forward_gap_fires_at_end_of_gap()
    {
        // 2027-03-28: 03:00 EET -> 04:00 EEST. 03:30 doesn't exist.
        var next = Next("30 3 * * *", new DateTimeOffset(2027, 3, 28, 0, 0, 0, TimeSpan.FromHours(2)), Bucharest);
        Assert.Equal(new DateTimeOffset(2027, 3, 28, 4, 0, 0, TimeSpan.FromHours(3)), next);

        var after = Next("30 3 * * *", next!.Value, Bucharest);
        Assert.Equal(new DateTimeOffset(2027, 3, 29, 3, 30, 0, TimeSpan.FromHours(3)), after);
    }

    [Fact]
    public void Fall_back_fixed_time_fires_once()
    {
        // 2026-10-25: 04:00 EEST -> 03:00 EET. 03:30 happens twice.
        var first = Next("30 3 * * *", new DateTimeOffset(2026, 10, 25, 0, 0, 0, TimeSpan.FromHours(3)), Bucharest);
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 3, 30, 0, TimeSpan.FromHours(3)), first);

        var second = Next("30 3 * * *", first!.Value, Bucharest);
        Assert.Equal(new DateTimeOffset(2026, 10, 26, 3, 30, 0, TimeSpan.FromHours(2)), second);
    }

    [Fact]
    public void Fall_back_interval_keeps_utc_cadence()
    {
        var hours = CronExpression.Parse("0 * * * *")
            .GetOccurrences(Utc(2026, 10, 24, 22), Utc(2026, 10, 25, 4), Bucharest)
            .Select(o => o.UtcDateTime)
            .ToList();

        var expected = Enumerable.Range(0, 6).Select(i => new DateTime(2026, 10, 24, 22, 0, 0, DateTimeKind.Utc).AddHours(i));
        Assert.Equal(expected, hours);
    }

    [Fact]
    public void Fall_back_interval_moves_from_first_pass_into_repeat()
    {
        // 03:45 EEST (00:45Z) -> next */30 slot is 03:00 EET (01:00Z), not 04:00 EET.
        var next = Next("*/30 * * * *", new DateTimeOffset(2026, 10, 25, 3, 45, 0, TimeSpan.FromHours(3)), Bucharest);
        Assert.Equal(Utc(2026, 10, 25, 1, 0), next);
    }

    [Fact]
    public void Spring_forward_interval_has_no_duplicates()
    {
        var list = CronExpression.Parse("*/30 * * * *")
            .GetOccurrences(Utc(2027, 3, 27, 23), Utc(2027, 3, 28, 3), Bucharest)
            .Select(o => o.UtcDateTime)
            .ToList();
        Assert.Equal(list.Distinct().Count(), list.Count);
        Assert.Equal(8, list.Count); // 4 hours of real time at 30-minute cadence
    }
}
