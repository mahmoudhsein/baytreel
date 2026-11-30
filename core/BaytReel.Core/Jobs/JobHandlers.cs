using System.Collections.Frozen;
using System.Text.Json;
using BaytReel.Core.Common;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Jobs;

/// <summary>
/// Runs one job type in the worker. A job can run more than once (a retry, or a lease that
/// expired while it was still working), so handlers must be idempotent. The tenant is already set
/// to the job's agency when the handler is resolved.
/// </summary>
public interface IJobHandler<in TPayload>
{
    Task HandleAsync(TPayload payload, JobContext context, CancellationToken cancellationToken);
}

/// <summary>About the running job. Also available to services through <see cref="IJobContextAccessor"/>.</summary>
public sealed record JobContext(Guid JobId, string Type, Guid? AgencyId, int Attempt, int MaxAttempts);

/// <summary>The job the current scope runs for, or null outside a job (e.g. in an HTTP request).</summary>
public interface IJobContextAccessor
{
    JobContext? Current { get; }
}

internal sealed class JobContextAccessor : IJobContextAccessor
{
    public JobContext? Current { get; set; }
}

/// <summary>Thrown by a handler when retrying cannot help (bad payload, missing entity). The job ends as failed.</summary>
public sealed class PermanentJobFailureException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A registered job type: its payload, handler and defaults.</summary>
public sealed record JobType(string Name, Type PayloadType, JobPriority Priority, int? MaxAttempts)
{
    public required Func<IServiceProvider, string, JobContext, CancellationToken, Task> Invoke { get; init; }
}

/// <summary>All job types the modules registered, by name and by payload type.</summary>
public sealed class JobTypeRegistry
{
    private readonly FrozenDictionary<string, JobType> _byName;
    private readonly FrozenDictionary<Type, JobType> _byPayload;

    public JobTypeRegistry(IEnumerable<JobType> types)
    {
        var list = types.ToList();
        var duplicate = list.GroupBy(t => t.Name).FirstOrDefault(g => g.Count() > 1)
            ?? list.GroupBy(t => t.PayloadType.FullName!).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"Job type registered twice: {duplicate.Key}. Each job type needs its own name and payload type.");
        }

        _byName = list.ToFrozenDictionary(t => t.Name);
        _byPayload = list.ToFrozenDictionary(t => t.PayloadType);
    }

    public IReadOnlyCollection<string> Names => _byName.Keys;

    public JobType? Find(string name) => _byName.GetValueOrDefault(name);

    public JobType For<TPayload>() => _byPayload.GetValueOrDefault(typeof(TPayload))
        ?? throw new InvalidOperationException($"No job type registered for payload {typeof(TPayload).Name}. Call AddJobHandler in the module.");
}

public static class JobHandlerRegistration
{
    /// <summary>
    /// Registers a job type. Modules call this from <c>Add&lt;Product&gt;()</c>, in both hosts: the API needs
    /// the name to enqueue, the worker the handler to run it.
    /// </summary>
    /// <param name="name">Dotted name, unique across modules: "fix.check_listing".</param>
    public static IServiceCollection AddJobHandler<TPayload, THandler>(
        this IServiceCollection services,
        string name,
        JobPriority priority = JobPriority.Normal,
        int? maxAttempts = null)
        where THandler : class, IJobHandler<TPayload>
    {
        services.AddScoped<THandler>();
        services.AddSingleton(new JobType(name, typeof(TPayload), priority, maxAttempts)
        {
            Invoke = (provider, payload, context, cancellationToken) =>
            {
                TPayload value;
                try
                {
                    value = JsonSerializer.Deserialize<TPayload>(payload, JsonDefaults.Options)
                        ?? throw new PermanentJobFailureException("Empty job payload.");
                }
                catch (JsonException ex)
                {
                    throw new PermanentJobFailureException("Job payload doesn't match its type.", ex);
                }

                return provider.GetRequiredService<THandler>().HandleAsync(value, context, cancellationToken);
            },
        });
        return services;
    }
}
