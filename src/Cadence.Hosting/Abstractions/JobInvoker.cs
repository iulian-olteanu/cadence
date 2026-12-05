using Cadence.Hosting.Models;

namespace Cadence.Hosting.Abstractions;

/// <summary>Delegate form of a job. Resolve scoped services from <see cref="JobContext.Services"/>.</summary>
public delegate Task JobInvoker(JobContext context, CancellationToken cancellationToken);