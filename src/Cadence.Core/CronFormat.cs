namespace Cadence;

/// <summary>Controls how many fields a cron expression is expected to have.</summary>
public enum CronFormat
{
    /// <summary>5 fields → standard (minute precision); 6 fields → leading seconds field.</summary>
    Auto = 0,

    /// <summary>Exactly 5 fields: minute hour day-of-month month day-of-week.</summary>
    Standard = 1,

    /// <summary>Exactly 6 fields: second minute hour day-of-month month day-of-week.</summary>
    IncludeSeconds = 2,
}

/// <summary>Thrown when a cron expression cannot be parsed.</summary>
public sealed class CronFormatException : FormatException
{
    public CronFormatException(string message) : base(message) { }

    public CronFormatException(string message, Exception innerException) : base(message, innerException) { }
}
