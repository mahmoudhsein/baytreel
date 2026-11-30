namespace BaytReel.Core.Jobs;

public sealed class JobOptions
{
    public const string SectionName = "Jobs";

    /// <summary>Jobs one worker process runs at the same time.</summary>
    public int Concurrency { get; set; } = 4;

    /// <summary>
    /// Non-interactive jobs one agency may have running at once, across all workers, so one agency's
    /// bulk run cannot take every slot. Interactive jobs don't count and aren't held back.
    /// </summary>
    public int PerAgencyConcurrency { get; set; } = 2;

    /// <summary>How often an idle worker looks for work; a notification wakes it sooner.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>A claimed job is the worker's until then; the worker renews it every third of it.</summary>
    public TimeSpan Lease { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How often expired leases (a worker that died) are put back in the queue.</summary>
    public TimeSpan ReclaimInterval { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan SchedulerInterval { get; set; } = TimeSpan.FromSeconds(30);

    public int DefaultMaxAttempts { get; set; } = 5;

    /// <summary>First retry delay; doubled each attempt (with jitter) up to <see cref="MaxRetryDelay"/>.</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(15);

    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Done jobs move to the archive after this long.</summary>
    public TimeSpan KeepDone { get; set; } = TimeSpan.FromDays(7);

    /// <summary>Failed and dead jobs stay on the admin page this long before moving to the archive.</summary>
    public TimeSpan KeepFailed { get; set; } = TimeSpan.FromDays(30);
}
