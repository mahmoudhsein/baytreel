using BaytReel.Core.Data;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Jobs;

/// <summary>
/// The worker host's job loop: <see cref="JobOptions.Concurrency"/> slots that claim and run jobs,
/// poll when idle, and wake early on a <c>NOTIFY</c> (notifications are only a shortcut: they are
/// lost when no worker listens, so polling is what guarantees progress). Also runs the scheduler and
/// reclaims expired leases.
/// </summary>
internal sealed class JobWorkerService(
    JobRunner runner,
    Scheduler scheduler,
    PlatformDataSource dataSource,
    IOptions<JobOptions> options,
    ILogger<JobWorkerService> logger) : BackgroundService
{
    private TaskCompletionSource _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void Wake() => Interlocked.Exchange(ref _wake, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        var prefix = $"{Environment.MachineName}:{Environment.ProcessId}";
        var loops = new List<Task>
        {
            ListenAsync(stoppingToken),
            EveryAsync("scheduler", settings.SchedulerInterval, async ct =>
            {
                if (await scheduler.RunDueAsync(ct) > 0)
                {
                    Wake();
                }
            }, stoppingToken),
            EveryAsync("lease reclaim", settings.ReclaimInterval, async ct =>
            {
                if (await runner.ReclaimExpiredAsync(ct) > 0)
                {
                    Wake();
                }
            }, stoppingToken),
        };
        for (var slot = 0; slot < Math.Max(1, settings.Concurrency); slot++)
        {
            loops.Add(SlotAsync($"{prefix}:{slot}", stoppingToken));
        }

        return Task.WhenAll(loops);
    }

    private async Task SlotAsync(string workerId, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var wake = _wake.Task;
            try
            {
                if (await runner.RunOnceAsync(workerId, stoppingToken))
                {
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Job slot {WorkerId} failed to claim work", workerId);
            }

            await WaitAsync(wake, options.Value.PollInterval, stoppingToken);
        }
    }

    private async Task EveryAsync(string name, TimeSpan interval, Func<CancellationToken, Task> work, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await work(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "The {Loop} loop failed", name);
            }

            await WaitAsync(Task.Delay(Timeout.Infinite, stoppingToken), interval, stoppingToken);
        }
    }

    private async Task ListenAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var conn = await dataSource.OpenAsync(stoppingToken);
                conn.Notification += (_, _) => Wake();
                await using (var listen = conn.CreateCommand())
                {
                    listen.CommandText = $"LISTEN {JobSql.Channel}";
                    await listen.ExecuteNonQueryAsync(stoppingToken);
                }

                while (!stoppingToken.IsCancellationRequested)
                {
                    await conn.WaitAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Job notifications lost; polling until reconnected");
                await WaitAsync(Task.Delay(Timeout.Infinite, stoppingToken), TimeSpan.FromSeconds(10), stoppingToken);
            }
        }
    }

    private static async Task WaitAsync(Task wake, TimeSpan timeout, CancellationToken stoppingToken)
    {
        try
        {
            await wake.WaitAsync(timeout, stoppingToken);
        }
        catch (TimeoutException)
        {
        }
        catch (OperationCanceledException)
        {
        }
    }
}
