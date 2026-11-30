using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Jobs;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace BaytReel.Core.Tests;

public sealed record EchoJob(string Value);

public sealed record FlakyJob(int FailuresBeforeSuccess);

public sealed record BrokenJob;

public sealed record LeadReplyJob;

/// <summary>What the test handlers saw.</summary>
public sealed class JobRecorder
{
    public ConcurrentQueue<(string Type, Guid? Tenant, int Attempt, string? Value)> Runs { get; } = new();
}

public sealed class EchoHandler(JobRecorder recorder, ITenantContext tenant, IJobContextAccessor job) : IJobHandler<EchoJob>
{
    public Task HandleAsync(EchoJob payload, JobContext context, CancellationToken cancellationToken)
    {
        Assert.Equal(context, job.Current);
        recorder.Runs.Enqueue((context.Type, tenant.AgencyId, context.Attempt, payload.Value));
        return Task.CompletedTask;
    }
}

public sealed class FlakyHandler(JobRecorder recorder) : IJobHandler<FlakyJob>
{
    public Task HandleAsync(FlakyJob payload, JobContext context, CancellationToken cancellationToken)
    {
        recorder.Runs.Enqueue((context.Type, context.AgencyId, context.Attempt, null));
        return context.Attempt <= payload.FailuresBeforeSuccess
            ? throw new InvalidOperationException("Temporary failure")
            : Task.CompletedTask;
    }
}

public sealed class BrokenHandler : IJobHandler<BrokenJob>
{
    public Task HandleAsync(BrokenJob payload, JobContext context, CancellationToken cancellationToken) =>
        throw new PermanentJobFailureException("The listing no longer exists.");
}

public sealed class LeadReplyHandler(JobRecorder recorder) : IJobHandler<LeadReplyJob>
{
    public Task HandleAsync(LeadReplyJob payload, JobContext context, CancellationToken cancellationToken)
    {
        recorder.Runs.Enqueue((context.Type, context.AgencyId, context.Attempt, null));
        return Task.CompletedTask;
    }
}

[Collection(ApiCollection.Name)]
public sealed class JobTests : IAsyncLifetime
{
    private const string Worker = "test-worker";

    private readonly ApiFixture _fixture;
    private readonly BaytReelApiFactory _factory;
    private readonly JobRecorder _recorder = new();

    public JobTests(ApiFixture fixture)
    {
        _fixture = fixture;
        _factory = fixture.CreateFactory(services =>
        {
            services.AddSingleton(_recorder);
            services.AddJobHandler<EchoJob, EchoHandler>("test.echo");
            services.AddJobHandler<FlakyJob, FlakyHandler>("test.flaky", maxAttempts: 3);
            services.AddJobHandler<BrokenJob, BrokenHandler>("test.broken");
            services.AddJobHandler<LeadReplyJob, LeadReplyHandler>("test.lead_reply", JobPriority.Interactive);
        });
    }

    public async Task InitializeAsync()
    {
        // Tests share one database; start each from an empty queue.
        await OwnerSqlAsync("DELETE FROM core.jobs; DELETE FROM core.schedules WHERE name LIKE 'test.%';");
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private JobRunner Runner => _factory.Services.GetRequiredService<JobRunner>();

    private async Task<Guid> EnqueueAsync<T>(Guid agencyId, T payload, EnqueueOptions? options = null)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        return await scope.ServiceProvider.GetRequiredService<IJobQueue>().EnqueueAsync(payload, options);
    }

    private async Task<Job> GetAsync(Guid id)
    {
        await using var db = _factory.Services.CreateScope().ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        return await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == id);
    }

    private static string EchoJson(string value) => System.Text.Json.JsonSerializer.Serialize(new EchoJob(value), JsonDefaults.Options);

    private async Task OwnerSqlAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(_fixture.OwnerConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task EnqueuedJob_RunsWithItsAgencyAsTenant()
    {
        var agency = await _factory.CreateAgencyAsync();
        var id = await EnqueueAsync(agency.Id, new EchoJob("hello"));

        Assert.True(await Runner.RunOnceAsync(Worker, default));
        Assert.False(await Runner.RunOnceAsync(Worker, default));

        var run = Assert.Single(_recorder.Runs);
        Assert.Equal(("test.echo", (Guid?)agency.Id, 1, (string?)"hello"), run);
        var job = await GetAsync(id);
        Assert.Equal(JobStatus.Done, job.Status);
        Assert.Equal(agency.Id, job.AgencyId);
        Assert.Null(job.LockedBy);
    }

    [Fact]
    public async Task SameIdempotencyKey_ReturnsTheFirstJob()
    {
        var agency = await _factory.CreateAgencyAsync();
        var other = await _factory.CreateAgencyAsync();
        var options = new EnqueueOptions { IdempotencyKey = "sync:2026-11-30" };

        var first = await EnqueueAsync(agency.Id, new EchoJob("a"), options);
        var second = await EnqueueAsync(agency.Id, new EchoJob("b"), options);
        var otherAgency = await EnqueueAsync(other.Id, new EchoJob("c"), options);

        Assert.Equal(first, second);
        Assert.NotEqual(first, otherAgency);
    }

    [Fact]
    public async Task FailedJob_IsRetriedWithBackoff_ThenSucceeds()
    {
        var agency = await _factory.CreateAgencyAsync();
        var id = await EnqueueAsync(agency.Id, new FlakyJob(FailuresBeforeSuccess: 1));

        Assert.True(await Runner.RunOnceAsync(Worker, default));
        var afterFailure = await GetAsync(id);
        Assert.Equal(JobStatus.Queued, afterFailure.Status);
        Assert.Contains("Temporary failure", afterFailure.LastError);
        Assert.True(afterFailure.RunAfter > _factory.Time.GetUtcNow());

        // Not ready until the backoff passes.
        Assert.False(await Runner.RunOnceAsync(Worker, default));
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(await Runner.RunOnceAsync(Worker, default));

        var job = await GetAsync(id);
        Assert.Equal(JobStatus.Done, job.Status);
        Assert.Equal(2, job.Attempts);
    }

    [Fact]
    public async Task JobOutOfAttempts_IsDead()
    {
        var agency = await _factory.CreateAgencyAsync();
        var id = await EnqueueAsync(agency.Id, new FlakyJob(FailuresBeforeSuccess: 10));

        for (var i = 0; i < 3; i++)
        {
            Assert.True(await Runner.RunOnceAsync(Worker, default));
            _factory.Time.Advance(TimeSpan.FromHours(2));
        }

        var job = await GetAsync(id);
        Assert.Equal(JobStatus.Dead, job.Status);
        Assert.Equal(3, job.Attempts);
        Assert.False(await Runner.RunOnceAsync(Worker, default));
    }

    [Fact]
    public async Task PermanentFailure_IsNotRetried()
    {
        var agency = await _factory.CreateAgencyAsync();
        var id = await EnqueueAsync(agency.Id, new BrokenJob());

        Assert.True(await Runner.RunOnceAsync(Worker, default));

        var job = await GetAsync(id);
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Equal(1, job.Attempts);
        Assert.Contains("no longer exists", job.LastError);
    }

    [Fact]
    public async Task AgencyAtItsConcurrencyCap_WaitsForOthers_ButInteractiveWorkStillRuns()
    {
        var busy = await _factory.CreateAgencyAsync();
        var quiet = await _factory.CreateAgencyAsync();
        var now = _factory.Time.GetUtcNow();
        // The busy agency already has two bulk jobs running (the default cap is 2).
        var running = string.Join(", ", Enumerable.Range(0, 2).Select(_ =>
            $"('{Guid.NewGuid()}', '{busy.Id}', 'test.echo', '{{}}', 'Running', 90, '{now:O}', 1, 5, 'other', '{now.AddMinutes(5):O}', '{now:O}', '{now:O}')"));
        await OwnerSqlAsync($"""
            INSERT INTO core.jobs (id, agency_id, type, payload, status, priority, run_after, attempts, max_attempts, locked_by, locked_until, created_at, updated_at)
            VALUES {running};
            """);

        var busyJob = await EnqueueAsync(busy.Id, new EchoJob("busy"), new EnqueueOptions { Priority = JobPriority.Bulk });
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        await EnqueueAsync(quiet.Id, new EchoJob("quiet"), new EnqueueOptions { Priority = JobPriority.Bulk });
        await EnqueueAsync(busy.Id, new LeadReplyJob());

        Assert.True(await Runner.RunOnceAsync(Worker, default));
        Assert.True(await Runner.RunOnceAsync(Worker, default));
        Assert.False(await Runner.RunOnceAsync(Worker, default));

        Assert.Equal(["test.lead_reply", "test.echo"], _recorder.Runs.Select(r => r.Type));
        Assert.Equal(quiet.Id, _recorder.Runs.Last().Tenant);
        Assert.Equal(JobStatus.Queued, (await GetAsync(busyJob)).Status);
    }

    [Fact]
    public async Task ExpiredLease_PutsTheJobBack()
    {
        var agency = await _factory.CreateAgencyAsync();
        var id = Guid.NewGuid();
        var now = _factory.Time.GetUtcNow();
        await OwnerSqlAsync($"""
            INSERT INTO core.jobs (id, agency_id, type, payload, status, priority, run_after, attempts, max_attempts, locked_by, locked_until, created_at, updated_at)
            VALUES ('{id}', '{agency.Id}', 'test.echo', '{EchoJson("again")}', 'Running', 50, '{now:O}', 1, 5, 'dead-worker', '{now.AddMinutes(-1):O}', '{now:O}', '{now:O}');
            """);

        Assert.Equal(1, await Runner.ReclaimExpiredAsync(default));
        Assert.True(await Runner.RunOnceAsync(Worker, default));

        Assert.Equal(JobStatus.Done, (await GetAsync(id)).Status);
        Assert.Equal(2, _recorder.Runs.Single().Attempt);
    }

    [Fact]
    public async Task AppRole_SeesOnlyItsAgencysJobs()
    {
        var a = await _factory.CreateAgencyAsync();
        var b = await _factory.CreateAgencyAsync();
        await EnqueueAsync(a.Id, new EchoJob("a"));
        await EnqueueAsync(b.Id, new EchoJob("b"));

        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(a.Id);
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

        var visible = await db.Jobs.Select(j => j.AgencyId).ToListAsync();
        Assert.Equal([a.Id], visible);
        await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlAsync($"UPDATE core.jobs SET status = 'Done'"));
    }

    [Fact]
    public async Task Scheduler_EnqueuesEachPeriodOnce_AndSkipsMissedPeriods()
    {
        var agency = await _factory.CreateAgencyAsync();
        var now = _factory.Time.GetUtcNow();
        var due = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero).AddMinutes(-1);
        await OwnerSqlAsync($"""
            INSERT INTO core.schedules (id, agency_id, name, job_type, payload, priority, interval, next_run_at, enabled)
            VALUES ('{Guid.NewGuid()}', '{agency.Id}', 'test.nightly', 'test.echo', '{EchoJson("nightly")}', 90, interval '1 day', '{due:O}', true);
            """);
        var scheduler = _factory.Services.GetRequiredService<Scheduler>();

        await scheduler.RunDueAsync(default);
        await scheduler.RunDueAsync(default);
        Assert.True(await Runner.RunOnceAsync(Worker, default));
        Assert.False(await Runner.RunOnceAsync(Worker, default));
        Assert.Equal(agency.Id, _recorder.Runs.Single().Tenant);

        // Down for three days: one run, then back on the daily grid.
        _factory.Time.Advance(TimeSpan.FromDays(3));
        await scheduler.RunDueAsync(default);
        await using var db = _factory.Services.CreateScope().ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        var schedule = await db.Schedules.AsNoTracking().SingleAsync(s => s.Name == "test.nightly");
        Assert.Equal(due.AddDays(4), schedule.NextRunAt);
        Assert.Equal(2, await db.Jobs.CountAsync(j => j.AgencyId == agency.Id && j.Type == "test.echo"));
    }

    [Fact]
    public async Task Admin_SeesDeadJobs_AndCanRetryThem_OthersGet404()
    {
        var agency = await _factory.CreateAgencyAsync();
        var id = await EnqueueAsync(agency.Id, new FlakyJob(FailuresBeforeSuccess: 3));
        for (var i = 0; i < 3; i++)
        {
            await Runner.RunOnceAsync(Worker, default);
            _factory.Time.Advance(TimeSpan.FromHours(2));
        }

        var admin = await _factory.AdminClientAsync();
        var dead = await admin.GetFromJsonAsync<List<AdminJobResponse>>("/api/admin/jobs?status=dead", JsonDefaults.Options);
        Assert.Equal(id, Assert.Single(dead!).Id);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/admin/jobs/{id}/retry", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/admin/jobs/{id}/retry", null)).StatusCode);
        // Runs again from attempt 1 (and fails again: the flaky job needs 3 failures first).
        Assert.True(await Runner.RunOnceAsync(Worker, default));
        Assert.Equal(1, (await GetAsync(id)).Attempts);

        Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.GetAsync("/api/admin/jobs")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.PostAsync($"/api/admin/jobs/{id}/retry", null)).StatusCode);
    }

    [Fact]
    public void RetryDelay_GrowsAndIsCapped()
    {
        var settings = new JobOptions();
        var fixedRandom = new Random(1);
        var first = JobRunner.RetryDelay(1, settings, fixedRandom);
        var fifth = JobRunner.RetryDelay(5, settings, fixedRandom);
        var late = JobRunner.RetryDelay(30, settings, fixedRandom);

        Assert.InRange(first, TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(18));
        Assert.InRange(fifth, TimeSpan.FromSeconds(192), TimeSpan.FromSeconds(288));
        Assert.InRange(late, TimeSpan.FromMinutes(48), TimeSpan.FromMinutes(72));
    }

    [Fact]
    public void NextRun_IsTheFirstGridPointAfterNow()
    {
        var due = new DateTimeOffset(2026, 11, 30, 2, 0, 0, TimeSpan.Zero);
        Assert.Equal(due.AddDays(1), Scheduler.NextRun(due, TimeSpan.FromDays(1), due.AddMinutes(5)));
        Assert.Equal(due.AddDays(3), Scheduler.NextRun(due, TimeSpan.FromDays(1), due.AddDays(2).AddHours(1)));
    }
}
