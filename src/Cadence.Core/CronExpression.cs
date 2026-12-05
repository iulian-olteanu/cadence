using System.Numerics;

namespace Cadence;

/// <summary>
/// An immutable, thread-safe cron expression.
/// </summary>
/// <remarks>
/// <para>Format: <c>[second] minute hour day-of-month month day-of-week</c>.</para>
/// <para>Supports <c>* , - /</c>, wrap-around ranges (<c>22-2</c>, <c>FRI-MON</c>), month and day names,
/// <c>?</c> in day fields, <c>L</c>, <c>L-n</c>, <c>LW</c>, <c>nW</c> in day-of-month, <c>nL</c> and <c>n#k</c>
/// in day-of-week, and the macros <c>@yearly @annually @monthly @weekly @daily @midnight @hourly
/// @every_minute @every_second</c>.</para>
/// <para>When both day-of-month and day-of-week are restricted (neither is <c>*</c>/<c>?</c>) a day matches if
/// <em>either</em> matches (POSIX/Vixie semantics).</para>
/// <para>Daylight saving: wall-clock times skipped by a forward transition fire at the first valid instant after
/// the gap. Wall-clock times repeated by a backward transition fire once (first offset) — unless the hour field
/// is an interval (<c>*</c> or contains <c>/</c>), in which case they fire in both passes so interval jobs keep
/// their cadence in UTC.</para>
/// </remarks>
public sealed partial class CronExpression : IEquatable<CronExpression>
{
    private const int MaxSearchYears = 30; // longest real cycle (leap day + weekday) is 28 years

    private ulong _seconds;
    private ulong _minutes;
    private uint _hours;
    private uint _daysOfMonth;
    private ushort _months;
    private byte _daysOfWeek;
    private DayOfMonthKind _domKind;
    private int _domValue;
    private DayOfWeekKind _dowKind;
    private int _dowDay;
    private int _dowNth;
    private bool _domWildcard;
    private bool _dowWildcard;
    private bool _hourInterval;

    private enum DayOfMonthKind : byte { Mask, Last, LastWeekday, NearestWeekday }

    private enum DayOfWeekKind : byte { Mask, Last, Nth }

    private CronExpression(string expression, bool includesSeconds)
    {
        Expression = expression;
        IncludesSeconds = includesSeconds;
    }

    /// <summary>The original (trimmed) expression text.</summary>
    public string Expression { get; }

    /// <summary>True when the expression has a seconds field.</summary>
    public bool IncludesSeconds { get; }

    /// <summary>
    /// Returns the next occurrence after <paramref name="from"/> (or at it, when <paramref name="inclusive"/>),
    /// evaluated in <paramref name="zone"/> (UTC when null). The result carries the zone's offset at that instant.
    /// Returns null when the expression never matches again.
    /// </summary>
    public DateTimeOffset? GetNextOccurrence(DateTimeOffset from, TimeZoneInfo? zone = null, bool inclusive = false)
    {
        zone ??= TimeZoneInfo.Utc;
        DateTime fromUtc = from.UtcDateTime;
        DateTime fromWall = DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(fromUtc, zone), DateTimeKind.Unspecified);

        bool After(DateTimeOffset candidate) => inclusive ? candidate >= from : candidate > from;

        DateTimeOffset? result = null;
        DateTime wall = Ceiling(fromWall, inclusive);

        for (int guard = 0; guard < 10_000; guard++)
        {
            DateTime? next = FindNextWall(wall);
            if (next is not { } w) break;

            if (zone.IsInvalidTime(w))
            {
                // Skipped by a forward DST transition → fire at the end of the gap.
                DateTimeOffset end = GapEnd(w, zone);
                if (After(end)) { result = end; break; }
                wall = w.AddSeconds(1);
                continue;
            }

            if (zone.IsAmbiguousTime(w))
            {
                (TimeSpan early, TimeSpan late) = AmbiguousOffsets(zone, w);
                var first = new DateTimeOffset(w, early);
                if (After(first)) { result = first; break; }

                if (_hourInterval)
                {
                    var second = new DateTimeOffset(w, late);
                    if (After(second)) { result = second; break; }
                    wall = w.AddSeconds(1);
                }
                else
                {
                    // Already past the first pass; non-interval jobs don't fire in the repeat.
                    wall = AmbiguousEnd(w, zone);
                }
                continue;
            }

            var candidate = new DateTimeOffset(w, zone.GetUtcOffset(w));
            if (After(candidate)) { result = candidate; break; }
            wall = w.AddSeconds(1);
        }

        // Interval jobs: when 'from' sits in the first pass of a repeated hour, the repeat (second pass)
        // begins before any later wall-clock time, so check it explicitly.
        if (_hourInterval && zone.IsAmbiguousTime(fromWall))
        {
            (TimeSpan early, TimeSpan late) = AmbiguousOffsets(zone, fromWall);
            if (zone.GetUtcOffset(fromUtc) == early)
            {
                DateTime start = AmbiguousStart(fromWall, zone);
                if (FindNextWall(start) is { } w2 && zone.IsAmbiguousTime(w2))
                {
                    var second = new DateTimeOffset(w2, late);
                    if (After(second) && (result is null || second < result)) result = second;
                }
            }
        }

        return result;
    }

    /// <summary>Returns the next UTC occurrence. <paramref name="fromUtc"/> must have <see cref="DateTimeKind.Utc"/>.</summary>
    public DateTime? GetNextOccurrence(DateTime fromUtc, bool inclusive = false)
    {
        if (fromUtc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("DateTime must have DateTimeKind.Utc.", nameof(fromUtc));
        return GetNextOccurrence(new DateTimeOffset(fromUtc), TimeZoneInfo.Utc, inclusive)?.UtcDateTime;
    }

    /// <summary>Enumerates occurrences in the given range.</summary>
    public IEnumerable<DateTimeOffset> GetOccurrences(
        DateTimeOffset from,
        DateTimeOffset to,
        TimeZoneInfo? zone = null,
        bool fromInclusive = true,
        bool toInclusive = false)
    {
        DateTimeOffset? next = GetNextOccurrence(from, zone, fromInclusive);
        while (next is { } n && (toInclusive ? n <= to : n < to))
        {
            yield return n;
            next = GetNextOccurrence(n, zone, inclusive: false);
        }
    }

    // ---- core search over wall-clock fields -------------------------------------------------------------

    private DateTime? FindNextWall(DateTime start)
    {
        int year = start.Year, month = start.Month, day = start.Day;
        int hour = start.Hour, minute = start.Minute, second = start.Second;
        int maxYear = Math.Min(9999, year + MaxSearchYears);

        while (year <= maxYear)
        {
            int m = NextBit(_months, month);
            if (m < 0) { year++; month = 1; day = 1; hour = minute = second = 0; continue; }
            if (m != month) { month = m; day = 1; hour = minute = second = 0; }

            int dim = DateTime.DaysInMonth(year, month);
            while (day <= dim && !DayMatches(year, month, day, dim)) { day++; hour = minute = second = 0; }
            if (day > dim) { month++; day = 1; hour = minute = second = 0; continue; }

            int h = NextBit(_hours, hour);
            if (h < 0) { day++; hour = minute = second = 0; continue; }
            if (h != hour) { hour = h; minute = second = 0; }

            int mi = NextBit(_minutes, minute);
            if (mi < 0) { hour++; minute = second = 0; continue; }
            if (mi != minute) { minute = mi; second = 0; }

            int s = NextBit(_seconds, second);
            if (s < 0) { minute++; second = 0; continue; }

            return new DateTime(year, month, day, hour, minute, s, DateTimeKind.Unspecified);
        }

        return null;
    }

    private bool DayMatches(int year, int month, int day, int daysInMonth)
    {
        if (_domWildcard && _dowWildcard) return true;
        if (_dowWildcard) return DayOfMonthMatches(year, month, day, daysInMonth);
        if (_domWildcard) return DayOfWeekMatches(year, month, day, daysInMonth);
        return DayOfMonthMatches(year, month, day, daysInMonth) || DayOfWeekMatches(year, month, day, daysInMonth);
    }

    private bool DayOfMonthMatches(int year, int month, int day, int dim) => _domKind switch
    {
        DayOfMonthKind.Mask => (_daysOfMonth & (1u << day)) != 0,
        DayOfMonthKind.Last => day == dim - _domValue,
        DayOfMonthKind.LastWeekday => day == LastWeekday(year, month, dim),
        DayOfMonthKind.NearestWeekday => day == NearestWeekday(year, month, _domValue, dim),
        _ => false,
    };

    private bool DayOfWeekMatches(int year, int month, int day, int dim)
    {
        int dow = (int)new DateTime(year, month, day).DayOfWeek;
        return _dowKind switch
        {
            DayOfWeekKind.Mask => (_daysOfWeek & (1 << dow)) != 0,
            DayOfWeekKind.Last => dow == _dowDay && day + 7 > dim,
            DayOfWeekKind.Nth => dow == _dowDay && ((day - 1) / 7) + 1 == _dowNth,
            _ => false,
        };
    }

    private static int LastWeekday(int year, int month, int dim) => new DateTime(year, month, dim).DayOfWeek switch
    {
        DayOfWeek.Saturday => dim - 1,
        DayOfWeek.Sunday => dim - 2,
        _ => dim,
    };

    private static int NearestWeekday(int year, int month, int target, int dim)
    {
        int d = Math.Min(target, dim);
        return new DateTime(year, month, d).DayOfWeek switch
        {
            DayOfWeek.Saturday => d == 1 ? 3 : d - 1,
            DayOfWeek.Sunday => d == dim ? d - 2 : d + 1,
            _ => d,
        };
    }

    private static int NextBit(ulong mask, int from)
    {
        if ((uint)from >= 64) return -1;
        ulong m = mask & (ulong.MaxValue << from);
        return m == 0 ? -1 : BitOperations.TrailingZeroCount(m);
    }

    // ---- time-zone helpers ------------------------------------------------------------------------------

    private static DateTime Ceiling(DateTime t, bool inclusive)
    {
        var truncated = new DateTime(t.Ticks - (t.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Unspecified);
        return inclusive && truncated == t ? truncated : truncated.AddSeconds(1);
    }

    private static DateTime TruncateToMinute(DateTime t) =>
        new(t.Ticks - (t.Ticks % TimeSpan.TicksPerMinute), DateTimeKind.Unspecified);

    private static DateTimeOffset GapEnd(DateTime invalidWall, TimeZoneInfo zone)
    {
        DateTime t = TruncateToMinute(invalidWall);
        do t = t.AddMinutes(1); while (zone.IsInvalidTime(t));
        return new DateTimeOffset(t, zone.GetUtcOffset(t));
    }

    private static (TimeSpan Early, TimeSpan Late) AmbiguousOffsets(TimeZoneInfo zone, DateTime wall)
    {
        TimeSpan[] offsets = zone.GetAmbiguousTimeOffsets(wall);
        TimeSpan early = offsets[0], late = offsets[0];
        foreach (TimeSpan o in offsets)
        {
            if (o > early) early = o;
            if (o < late) late = o;
        }
        return (early, late); // larger offset = earlier instant = first pass
    }

    private static DateTime AmbiguousStart(DateTime wall, TimeZoneInfo zone)
    {
        DateTime t = TruncateToMinute(wall);
        while (zone.IsAmbiguousTime(t.AddMinutes(-1))) t = t.AddMinutes(-1);
        return t;
    }

    private static DateTime AmbiguousEnd(DateTime wall, TimeZoneInfo zone)
    {
        DateTime t = TruncateToMinute(wall);
        do t = t.AddMinutes(1); while (zone.IsAmbiguousTime(t));
        return t;
    }

    // ---- equality -------------------------------------------------------------------------------------

    public bool Equals(CronExpression? other) =>
        other is not null &&
        _seconds == other._seconds && _minutes == other._minutes && _hours == other._hours &&
        _daysOfMonth == other._daysOfMonth && _months == other._months && _daysOfWeek == other._daysOfWeek &&
        _domKind == other._domKind && _domValue == other._domValue &&
        _dowKind == other._dowKind && _dowDay == other._dowDay && _dowNth == other._dowNth &&
        _domWildcard == other._domWildcard && _dowWildcard == other._dowWildcard &&
        _hourInterval == other._hourInterval;

    public override bool Equals(object? obj) => Equals(obj as CronExpression);

    public override int GetHashCode()
    {
        var h = new HashCode();
        h.Add(_seconds); h.Add(_minutes); h.Add(_hours); h.Add(_daysOfMonth); h.Add(_months); h.Add(_daysOfWeek);
        h.Add(_domKind); h.Add(_domValue); h.Add(_dowKind); h.Add(_dowDay); h.Add(_dowNth);
        return h.ToHashCode();
    }

    public static bool operator ==(CronExpression? left, CronExpression? right) =>
        left is null ? right is null : left.Equals(right);

    public static bool operator !=(CronExpression? left, CronExpression? right) => !(left == right);

    public override string ToString() => Expression;
}
