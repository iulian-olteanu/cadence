using System.Diagnostics.CodeAnalysis;

namespace Cadence;

public sealed partial class CronExpression
{
    private static readonly string[] MonthNames =
        ["JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC"];

    private static readonly string[] DayNames = ["SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT"];

    private static readonly char[] Whitespace = [' ', '\t'];

    /// <param name="Name"></param>
    /// <param name="Min"></param>
    /// <param name="Max">Upper bound used for '*' and wrap-around ranges.</param>
    /// <param name="LiteralMax">Largest literal accepted (7 for day-of-week, alias of Sunday).</param>
    /// <param name="Names"></param>
    /// <param name="NameBase"></param>
    /// <param name="AllowQuestion"></param>
    private readonly record struct Field(
        string Name, int Min, int Max, int LiteralMax, string[]? Names, int NameBase, bool AllowQuestion);

    private static readonly Field SecondField = new("second", 0, 59, 59, null, 0, false);
    private static readonly Field MinuteField = new("minute", 0, 59, 59, null, 0, false);
    private static readonly Field HourField = new("hour", 0, 23, 23, null, 0, false);
    private static readonly Field DayOfMonthField = new("day-of-month", 1, 31, 31, null, 0, true);
    private static readonly Field MonthField = new("month", 1, 12, 12, MonthNames, 1, false);
    private static readonly Field DayOfWeekField = new("day-of-week", 0, 6, 7, DayNames, 0, true);

    /// <summary>Parses a cron expression.</summary>
    /// <exception cref="CronFormatException">The expression is invalid.</exception>
    public static CronExpression Parse(string expression, CronFormat format = CronFormat.Auto)
    {
        ArgumentNullException.ThrowIfNull(expression);
        try
        {
            return ParseCore(expression, format);
        }
        catch (CronFormatException ex)
        {
            throw new CronFormatException($"Invalid cron expression '{expression}': {ex.Message}", ex);
        }
    }

    /// <summary>Attempts to parse a cron expression without throwing.</summary>
    public static bool TryParse(
        [NotNullWhen(true)] string? expression,
        [NotNullWhen(true)] out CronExpression? result,
        CronFormat format = CronFormat.Auto)
    {
        result = null;
        if (expression is null) return false;
        try
        {
            result = ParseCore(expression, format);
            return true;
        }
        catch (CronFormatException)
        {
            return false;
        }
    }

    private static CronExpression ParseCore(string expression, CronFormat format)
    {
        string source = expression.Trim();
        if (source.Length == 0) throw Error("expression is empty");

        string body = source.ToUpperInvariant();
        bool includesSeconds;
        string[] parts;

        if (body[0] == '@')
        {
            (body, includesSeconds) = ExpandMacro(body);
            parts = body.Split(Whitespace, StringSplitOptions.RemoveEmptyEntries);
        }
        else
        {
            parts = body.Split(Whitespace, StringSplitOptions.RemoveEmptyEntries);
            includesSeconds = (format, parts.Length) switch
            {
                (CronFormat.Standard, 5) => false,
                (CronFormat.IncludeSeconds, 6) => true,
                (CronFormat.Auto, 5) => false,
                (CronFormat.Auto, 6) => true,
                (CronFormat.Standard, _) => throw Error($"expected 5 fields, got {parts.Length}"),
                (CronFormat.IncludeSeconds, _) => throw Error($"expected 6 fields, got {parts.Length}"),
                _ => throw Error(
                    $"expected 5 fields (minute hour day-of-month month day-of-week) or 6 fields (leading seconds), got {parts.Length}"),
            };
        }

        var e = new CronExpression(source, includesSeconds);
        int i = 0;
        e._seconds = includesSeconds ? ParseList(parts[i++], SecondField) : 1UL;
        e._minutes = ParseList(parts[i++], MinuteField);

        string hourToken = parts[i++];
        e._hours = (uint)ParseList(hourToken, HourField);
        e._hourInterval = hourToken.Contains('*') || hourToken.Contains('/');

        e.ParseDayOfMonth(parts[i++]);
        e._months = (ushort)ParseList(parts[i++], MonthField);
        e.ParseDayOfWeek(parts[i]);
        return e;
    }

    private static (string Body, bool IncludesSeconds) ExpandMacro(string macro) => macro switch
    {
        "@YEARLY" or "@ANNUALLY" => ("0 0 1 1 *", false),
        "@MONTHLY" => ("0 0 1 * *", false),
        "@WEEKLY" => ("0 0 * * 0", false),
        "@DAILY" or "@MIDNIGHT" => ("0 0 * * *", false),
        "@HOURLY" => ("0 * * * *", false),
        "@EVERY_MINUTE" => ("* * * * *", false),
        "@EVERY_SECOND" => ("* * * * * *", true),
        _ => throw Error($"unknown macro '{macro.ToLowerInvariant()}'"),
    };

    private void ParseDayOfMonth(string token)
    {
        _domWildcard = token is "*" or "?";

        if (token == "L")
        {
            _domKind = DayOfMonthKind.Last;
            _domValue = 0;
            return;
        }

        if (token.StartsWith("L-", StringComparison.Ordinal))
        {
            int offset = ParseNumber(token[2..], DayOfMonthField, "offset");
            if (offset > 30) throw Error($"day-of-month offset L-{offset} out of range 0-30");
            _domKind = DayOfMonthKind.Last;
            _domValue = offset;
            return;
        }

        if (token == "LW")
        {
            _domKind = DayOfMonthKind.LastWeekday;
            return;
        }

        if (token.Length > 1 && token[^1] == 'W')
        {
            _domKind = DayOfMonthKind.NearestWeekday;
            _domValue = ParseValue(token[..^1], DayOfMonthField);
            return;
        }

        if (token.Contains('L') || token.Contains('W'))
            throw Error("'L' and 'W' must be used on their own in the day-of-month field");

        _domKind = DayOfMonthKind.Mask;
        _daysOfMonth = (uint)ParseList(token, DayOfMonthField);
    }

    private void ParseDayOfWeek(string token)
    {
        _dowWildcard = token is "*" or "?";

        int hash = token.IndexOf('#');
        if (hash >= 0)
        {
            _dowKind = DayOfWeekKind.Nth;
            _dowDay = ParseValue(token[..hash], DayOfWeekField) % 7;
            _dowNth = ParseNumber(token[(hash + 1)..], DayOfWeekField, "occurrence");
            if (_dowNth is < 1 or > 5) throw Error($"day-of-week occurrence #{_dowNth} out of range 1-5");
            return;
        }

        if (token.Length > 1 && token[^1] == 'L')
        {
            _dowKind = DayOfWeekKind.Last;
            _dowDay = ParseValue(token[..^1], DayOfWeekField) % 7;
            return;
        }

        _dowKind = DayOfWeekKind.Mask;
        _daysOfWeek = (byte)ParseList(token, DayOfWeekField);
    }

    private static ulong ParseList(string token, in Field field)
    {
        ulong mask = 0;
        foreach (string part in token.Split(','))
        {
            if (part.Length == 0) throw Error($"empty list element in {field.Name} field");
            mask |= ParsePart(part, field);
        }
        return mask;
    }

    private static ulong ParsePart(string part, in Field field)
    {
        int step = 1;
        string range = part;
        bool hasStep = false;

        int slash = part.IndexOf('/');
        if (slash >= 0)
        {
            hasStep = true;
            range = part[..slash];
            step = ParseNumber(part[(slash + 1)..], field, "step");
            int span = field.Max - field.Min + 1;
            if (step < 1 || step > span) throw Error($"step {step} out of range 1-{span} in {field.Name} field");
        }

        int lo, hi;
        if (range is "*" or "?")
        {
            if (range == "?" && !field.AllowQuestion) throw Error($"'?' is not allowed in the {field.Name} field");
            lo = field.Min;
            hi = field.Max;
        }
        else
        {
            int dash = range.IndexOf('-');
            if (dash >= 0)
            {
                lo = ParseValue(range[..dash], field);
                hi = ParseValue(range[(dash + 1)..], field);
            }
            else
            {
                lo = ParseValue(range, field);
                hi = hasStep ? field.Max : lo; // "a/s" means a..max every s
            }
        }

        return BuildMask(lo, hi, step, field);
    }

    private static ulong BuildMask(int lo, int hi, int step, in Field field)
    {
        bool sundayAlias = field.LiteralMax > field.Max; // day-of-week: 7 == 0
        if (sundayAlias && lo == 7)
        {
            lo = 0;
            if (hi == 7) hi = 0;
        }

        ulong mask = 0;
        if (lo <= hi)
        {
            for (int v = lo; v <= hi; v += step)
                mask |= 1UL << (sundayAlias && v == 7 ? 0 : v);
        }
        else
        {
            // Wrap-around range, e.g. hours 22-2 or FRI-MON.
            int cycle = field.Max - field.Min + 1;
            int count = (field.Max - lo + 1) + (hi - field.Min + 1);
            for (int k = 0; k < count; k += step)
            {
                int v = lo + k;
                if (v > field.Max) v -= cycle;
                mask |= 1UL << v;
            }
        }
        return mask;
    }

    private static int ParseValue(string token, in Field field)
    {
        if (token.Length == 0) throw Error($"missing value in {field.Name} field");

        int value;
        if (char.IsAsciiDigit(token[0]))
        {
            value = ParseNumber(token, field, "value");
        }
        else if (field.Names is not null && Array.IndexOf(field.Names, token) is var idx and >= 0)
        {
            value = idx + field.NameBase;
        }
        else
        {
            throw Error($"invalid {field.Name} value '{token}'");
        }

        if (value < field.Min || value > field.LiteralMax)
            throw Error($"{field.Name} value {value} out of range {field.Min}-{field.LiteralMax}");
        return value;
    }

    private static int ParseNumber(string token, in Field field, string what)
    {
        if (token.Length is 0 or > 4) throw Error($"invalid {field.Name} {what} '{token}'");
        int value = 0;
        foreach (char c in token)
        {
            if (!char.IsAsciiDigit(c)) throw Error($"invalid {field.Name} {what} '{token}'");
            value = (value * 10) + (c - '0');
        }
        return value;
    }

    private static CronFormatException Error(string message) => new(message);
}
