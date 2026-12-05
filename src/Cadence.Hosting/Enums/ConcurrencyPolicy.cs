namespace Cadence.Hosting.Enums;

public enum ConcurrencyPolicy
{
    /// <summary>An occurrence that comes due while the previous run is still going is skipped.</summary>
    SkipIfRunning = 0,

    /// <summary>Runs may overlap.</summary>
    Allow = 1,
}