using Cadence.Hosting.Abstractions;
using Cadence.Hosting.Models;
using Cadence.Schedules.Abstractions;

namespace Cadence.Hosting;

internal sealed record JobDefinition(
    string Name, Func<TimeZoneInfo, ISchedule> ScheduleFactory, JobInvoker Invoker, JobOptions Options);