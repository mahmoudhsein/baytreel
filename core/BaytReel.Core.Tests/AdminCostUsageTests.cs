using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Ai;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Products;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BaytReel.Core.Tests;

[Collection(ApiCollection.Name)]
public sealed class AdminCostUsageTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    [Fact]
    public async Task AdminOnly_AndProviderTableNotReadableByAppRole()
    {
        var client = await _factory.CreateSignedInClientAsync();
        await (await client.GetAsync("/api/admin/cost-usage")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await client.GetAsync("/api/admin/ai-provider-alerts")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await client.PutAsJsonAsync("/api/admin/cost-usage/2001-02/zernio", new { amountUsd = 99 }))
            .AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);

        await using var conn = new NpgsqlConnection(fixture.AppConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM core.provider_costs", conn);
        var denied = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteScalarAsync());
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
    }

    [Fact]
    public async Task ProviderAlerts_AggregateByProviderAndError_AndDistinguishLaterSuccess()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var other = await _factory.CreateAgencyAsync(Product.Fix);
        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        var now = DateTimeOffset.FromUnixTimeSeconds(scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().ToUnixTimeSeconds());

        AiCall Call(Guid agencyId, string provider, DateTimeOffset at, AiCallOutcome outcome, string? error, bool batch = false) => new()
        {
            Id = Guid.NewGuid(), AgencyId = agencyId, CreatedAt = at, Product = Product.Fix,
            Task = "fix.check_listing", PromptVersion = "test", Provider = provider, Model = "test",
            Batch = batch, Urgency = AiUrgency.Bulk, Outcome = outcome, ErrorCode = error,
        };

        const string billing = AiProviderErrors.Billing;
        const string authentication = AiProviderErrors.Authentication;
        db.AiCalls.AddRange(
            Call(agency.Id, "billing-test", now.AddHours(-5), AiCallOutcome.Failed, billing),
            Call(other.Id, "billing-test", now.AddHours(-2), AiCallOutcome.Failed, billing, true),
            Call(agency.Id, "billing-test", now.AddHours(-4), AiCallOutcome.Failed, authentication),
            Call(other.Id, "billing-test", now.AddHours(-1), AiCallOutcome.Failed, authentication),
            Call(agency.Id, "auth-recovered", now.AddHours(-3), AiCallOutcome.Failed, authentication),
            Call(agency.Id, "auth-recovered", now.AddHours(-1), AiCallOutcome.Ok, null),
            Call(agency.Id, "old-auth", now.AddHours(-25), AiCallOutcome.Failed, authentication),
            Call(agency.Id, "billing-test", now.AddHours(-25), AiCallOutcome.Failed, billing),
            Call(agency.Id, "billing-test", now.AddHours(-1), AiCallOutcome.Failed, "provider_error"),
            Call(agency.Id, "billing-test", now.AddHours(-1), AiCallOutcome.Ok, null, true),
            Call(agency.Id, "billing-test", now.AddHours(-3), AiCallOutcome.Ok, null),
            Call(agency.Id, "billing-recovered", now.AddHours(-3), AiCallOutcome.Failed, billing),
            Call(agency.Id, "billing-recovered", now.AddHours(-1), AiCallOutcome.Ok, null),
            Call(agency.Id, "old-billing", now.AddHours(-25), AiCallOutcome.Failed, billing),
            Call(agency.Id, "agency-budget", now.AddHours(-1), AiCallOutcome.BudgetExceeded, "budget_exceeded"),
            Call(agency.Id, "provider-other", now.AddHours(-1), AiCallOutcome.Failed, "provider_error"));
        await db.SaveChangesAsync();

        var admin = await _factory.AdminClientAsync();
        var alerts = await admin.GetFromJsonAsync<List<AdminAiProviderAlert>>("/api/admin/ai-provider-alerts", JsonDefaults.Options);
        Assert.NotNull(alerts);
        var active = Assert.Single(alerts, a => a.Provider == "billing-test" && a.ErrorCode == billing);
        Assert.Equal(2, active.Rejected);
        Assert.Equal(now.AddHours(-2), active.LastRejectedAt);
        Assert.Null(active.LastSuccessfulAt);
        var auth = Assert.Single(alerts, a => a.Provider == "billing-test" && a.ErrorCode == authentication);
        Assert.Equal(2, auth.Rejected);
        Assert.Equal(now.AddHours(-1), auth.LastRejectedAt);
        Assert.Null(auth.LastSuccessfulAt);
        var authRecovered = Assert.Single(alerts, a => a.Provider == "auth-recovered" && a.ErrorCode == authentication);
        Assert.Equal(now.AddHours(-1), authRecovered.LastSuccessfulAt);
        var recovered = Assert.Single(alerts, a => a.Provider == "billing-recovered" && a.ErrorCode == billing);
        Assert.Equal(now.AddHours(-1), recovered.LastSuccessfulAt);
        Assert.DoesNotContain(alerts, a => a.Provider is "old-billing" or "old-auth" or "agency-budget" or "provider-other");
    }

    [Fact]
    public async Task MonthlyLedger_GroupsByAgencyTaskModelAndBatch_AndUsesBothMonthBounds()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();

        AiCall Call(DateTimeOffset at, string model, bool batch, AiCallOutcome outcome, decimal cost, long tokens = 0) => new()
        {
            Id = Guid.NewGuid(), AgencyId = agency.Id, CreatedAt = at, Product = Product.Fix,
            Task = "fix.check_listing", PromptVersion = "test", Provider = "anthropic", Model = model,
            Batch = batch, Urgency = AiUrgency.Bulk, Outcome = outcome, CostUsd = cost, InputTokens = tokens,
            OutputTokens = tokens / 2, CacheReadTokens = tokens / 4, CacheWriteTokens = tokens / 8,
        };

        var start = new DateTimeOffset(2002, 3, 1, 0, 0, 0, TimeSpan.Zero);
        var end = start.AddMonths(1);
        db.AiCalls.AddRange(
            Call(start.AddSeconds(-1), "old", true, AiCallOutcome.Ok, 1m),
            Call(start, "sonnet", true, AiCallOutcome.Ok, 0.002m, 800),
            Call(start.AddDays(1), "sonnet", true, AiCallOutcome.Failed, 0.001m, 400),
            Call(start.AddDays(2), "sonnet", true, AiCallOutcome.BudgetExceeded, 0m),
            Call(start.AddDays(3), "sonnet", false, AiCallOutcome.Ok, 0.004m),
            Call(start.AddDays(4), "opus", true, AiCallOutcome.Ok, 0.006m),
            Call(end, "next", true, AiCallOutcome.Ok, 2m));
        await db.SaveChangesAsync();

        var admin = await _factory.AdminClientAsync();
        var usage = await admin.GetFromJsonAsync<AdminCostUsageResponse>("/api/admin/cost-usage?month=2002-03", JsonDefaults.Options);
        Assert.NotNull(usage);
        Assert.Equal("2002-03", usage.Month);
        var rows = usage.Ai.Where(r => r.AgencyId == agency.Id).ToList();
        Assert.Equal(3, rows.Count);
        var sonnetBatch = Assert.Single(rows, r => r.Model == "sonnet" && r.Batch);
        Assert.Equal((3, 1, 1), (sonnetBatch.Calls, sonnetBatch.Failed, sonnetBatch.Refused));
        Assert.Equal((1200L, 600L, 300L, 150L), (sonnetBatch.InputTokens, sonnetBatch.OutputTokens, sonnetBatch.CacheReadTokens, sonnetBatch.CacheWriteTokens));
        Assert.Equal(0.003m, sonnetBatch.CostUsd);
        Assert.Equal(0.013m, rows.Sum(r => r.CostUsd));
        Assert.Equal(7, usage.Signals.Count);
    }

    [Fact]
    public async Task ProviderCosts_AreMonthly_Auditable_AndDistinguishZeroFromUnknown()
    {
        var admin = await _factory.AdminClientAsync();
        const string month = "2003-07";
        const string url = "/api/admin/cost-usage/" + month + "/zernio";

        async Task<AdminProviderCostRow> ReadAsync(string key)
        {
            var result = await admin.GetFromJsonAsync<AdminCostUsageResponse>("/api/admin/cost-usage?month=" + key, JsonDefaults.Options);
            return Assert.Single(result!.Providers, p => p.Provider == "zernio");
        }

        Assert.Null((await ReadAsync(month)).AmountUsd);
        (await admin.PutAsJsonAsync(url, new { amountUsd = 0m })).EnsureSuccessStatusCode();
        Assert.Equal(0m, (await ReadAsync(month)).AmountUsd);
        (await admin.PutAsJsonAsync(url, new { amountUsd = 12.34m })).EnsureSuccessStatusCode();
        Assert.Equal(12.34m, (await ReadAsync(month)).AmountUsd);
        Assert.Null((await ReadAsync("2003-08")).AmountUsd);
        (await admin.PutAsJsonAsync(url, new { amountUsd = (decimal?)null })).EnsureSuccessStatusCode();
        Assert.Null((await ReadAsync(month)).AmountUsd);

        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        var audited = await db.AuditLog.AnyAsync(a => a.Action == "admin.provider_cost_updated" &&
            a.EntityId == month + "/zernio" && a.ByPlatformAdmin);
        Assert.True(audited);
    }

    [Fact]
    public async Task InvalidMonthProviderAndAmountsAreRefused()
    {
        var admin = await _factory.AdminClientAsync();
        const string path = "/api/admin/cost-usage/2003-09/zernio";
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/cost-usage?month=2026-99")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync(path, new { amountUsd = -1m })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync(path, new { amountUsd = 1.001m })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync("/api/admin/cost-usage/2003-09/not-a-provider", new { amountUsd = 1 })).StatusCode);
    }
}
