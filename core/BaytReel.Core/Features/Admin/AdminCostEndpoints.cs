using System.Globalization;
using System.Text.Json.Serialization;
using BaytReel.Core.Ai;
using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Products;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Features.Admin;

public sealed record AdminAiCostRow(
    Guid AgencyId, string AgencyName, Product? Product, string Task, string Provider, string Model, bool Batch,
    int Calls, int Failed, int Refused, long InputTokens, long OutputTokens, long CacheReadTokens, long CacheWriteTokens, decimal CostUsd);

public sealed record AdminAiProviderAlert(
    string Provider, string ErrorCode, int Rejected, DateTimeOffset LastRejectedAt, DateTimeOffset? LastSuccessfulAt);

public sealed record AdminProviderCostRow(string Provider, decimal? AmountUsd, DateTimeOffset? UpdatedAt);

public sealed class AdminUsageSignal
{
    public required string Key { get; init; }
    public long Quantity { get; init; }
}

public sealed record AdminCostUsageResponse(
    string Month, IReadOnlyList<AdminAiCostRow> Ai, IReadOnlyList<AdminProviderCostRow> Providers, IReadOnlyList<AdminUsageSignal> Signals);

public sealed record SetProviderCostRequest([property: JsonRequired] decimal? AmountUsd);

/// <summary>Platform staff only. Estimated AI spend, local usage indicators and manually reconciled provider costs.
/// It does not call any billing or AI provider or estimate a non-AI charge from incomplete usage data.</summary>
public static class AdminCostEndpoints
{
    private static readonly string[] Providers =
    [
        "anthropic", "azure_database_registry", "azure_compute", "azure_monitor", "azure_speech",
        "zernio", "meta", "r2", "email", "github", "domain",
    ];

    public static IEndpointRouteBuilder MapAdminCostEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin").WithTags("Admin").RequirePlatformAdmin();
        group.MapGet("/ai-provider-alerts", GetProviderAlerts).WithName("AdminAiProviderAlerts");
        group.MapGet("/cost-usage", GetUsage).WithName("AdminCostUsage");
        group.MapPut("/cost-usage/{month}/{provider}", SetCost).WithName("AdminSetProviderCost");
        return app;
    }

    private static async Task<Ok<IReadOnlyList<AdminAiProviderAlert>>> GetProviderAlerts(
        IPlatformDb platformDb, TimeProvider time, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var now = time.GetUtcNow();
        var cutoff = now.AddHours(-24);
        var recent = db.AiCalls.AsNoTracking().Where(c => c.CreatedAt >= cutoff && c.CreatedAt <= now);
        var failures = await recent
            .Where(c => c.Outcome == AiCallOutcome.Failed &&
                (c.ErrorCode == AiProviderErrors.Billing || c.ErrorCode == AiProviderErrors.Authentication))
            .GroupBy(c => new { c.Provider, c.ErrorCode })
            .Select(g => new { g.Key.Provider, ErrorCode = g.Key.ErrorCode!, Rejected = g.Count(), LastRejectedAt = g.Max(c => c.CreatedAt) })
            .OrderByDescending(g => g.LastRejectedAt)
            .ToListAsync(cancellationToken);

        if (failures.Count == 0)
        {
            return TypedResults.Ok<IReadOnlyList<AdminAiProviderAlert>>([]);
        }

        var providers = failures.Select(f => f.Provider).Distinct().ToArray();
        // A later non-batch answer is evidence of a successful call, not proof of the provider's balance or key validity across all services.
        var successes = await recent
            .Where(c => providers.Contains(c.Provider) && c.Outcome == AiCallOutcome.Ok && !c.Batch)
            .GroupBy(c => c.Provider)
            .Select(g => new { Provider = g.Key, LastSuccessfulAt = g.Max(c => c.CreatedAt) })
            .ToDictionaryAsync(g => g.Provider, g => g.LastSuccessfulAt, cancellationToken);
        return TypedResults.Ok<IReadOnlyList<AdminAiProviderAlert>>(failures.Select(f =>
            new AdminAiProviderAlert(f.Provider, f.ErrorCode, f.Rejected, f.LastRejectedAt,
                successes.TryGetValue(f.Provider, out var succeededAt) && succeededAt > f.LastRejectedAt ? succeededAt : null)).ToList());
    }

    private static bool TryMonth(string? month, TimeProvider time, out DateTimeOffset start, out DateTimeOffset end)
    {
        var now = time.GetUtcNow();
        var current = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        start = current;
        end = current.AddMonths(1);
        if (month is null)
        {
            return true;
        }

        if (month.Length != 7
            || !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            || date.Year < 2000 || date.Year > current.Year)
        {
            return false;
        }

        start = new DateTimeOffset(date.Year, date.Month, 1, 0, 0, 0, TimeSpan.Zero);
        end = start.AddMonths(1);
        return start <= current;
    }

    private static string MonthKey(DateTimeOffset start) => start.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private static async Task<Results<Ok<AdminCostUsageResponse>, ValidationProblem>> GetUsage(
        string? month, IPlatformDb platformDb, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!TryMonth(month, time, out var start, out var end))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["month"] = [ValidationCodes.OutOfRange] });
        }

        var key = MonthKey(start);
        await using var db = platformDb.Create();
        var usage = await db.AiCalls.AsNoTracking()
            .Where(c => c.CreatedAt >= start && c.CreatedAt < end)
            .GroupBy(c => new { c.AgencyId, c.Product, c.Task, c.Provider, c.Model, c.Batch })
            .Select(g => new
            {
                g.Key,
                Calls = g.Count(),
                Failed = g.Count(c => c.Outcome == AiCallOutcome.Failed),
                Refused = g.Count(c => c.Outcome == AiCallOutcome.BudgetExceeded),
                Input = g.Sum(c => c.InputTokens),
                Output = g.Sum(c => c.OutputTokens),
                CacheRead = g.Sum(c => c.CacheReadTokens),
                CacheWrite = g.Sum(c => c.CacheWriteTokens),
                Cost = g.Sum(c => c.CostUsd),
            })
            .OrderByDescending(g => g.Cost)
            .ToListAsync(cancellationToken);
        var names = await db.Agencies.AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Name, cancellationToken);
        var ai = usage.Select(u => new AdminAiCostRow(
            u.Key.AgencyId, names.GetValueOrDefault(u.Key.AgencyId, "?"), u.Key.Product,
            u.Key.Task, u.Key.Provider, u.Key.Model, u.Key.Batch, u.Calls, u.Failed, u.Refused,
            u.Input, u.Output, u.CacheRead, u.CacheWrite, u.Cost)).ToList();

        var saved = await db.ProviderCosts.AsNoTracking().Where(c => c.Month == key)
            .ToDictionaryAsync(c => c.Provider, cancellationToken);
        var providers = Providers.Select(p => new AdminProviderCostRow(p,
            saved.GetValueOrDefault(p)?.AmountUsd, saved.GetValueOrDefault(p)?.UpdatedAt)).ToList();

        // Read-only platform aggregates across the existing product schemas. No content, credentials, contact
        // details or provider calls. Historical counts reflect retained local records, NOT invoice quantities.
        var signals = await db.Database.SqlQuery<AdminUsageSignal>($"""
            SELECT 'whatsapp_messages' AS key, count(*) AS quantity
            FROM assistant.lead_messages m
            JOIN assistant.leads l ON l.agency_id = m.agency_id AND l.id = m.lead_id
            WHERE l.channel = 'Whatsapp' AND m.side = 'Team' AND m.external_id IS NOT NULL
                AND m.send_error IS NULL AND m.created_at >= {start} AND m.created_at < {end}
            UNION ALL
            SELECT 'whatsapp_templates', count(*)
            FROM assistant.lead_messages m
            JOIN assistant.leads l ON l.agency_id = m.agency_id AND l.id = m.lead_id
            WHERE l.channel = 'Whatsapp' AND m.side = 'Team' AND m.is_template
                AND m.external_id IS NOT NULL AND m.send_error IS NULL
                AND m.created_at >= {start} AND m.created_at < {end}
            UNION ALL
            SELECT 'assistant_voice_notes', count(*)
            FROM assistant.lead_messages
            WHERE transcribed AND side = 'Lead' AND created_at >= {start} AND created_at < {end}
            UNION ALL
            SELECT 'studio_voice_notes', count(*)
            FROM studio.draft_voice_notes
            WHERE transcript IS NOT NULL AND transcript <> '' AND created_at >= {start} AND created_at < {end}
            UNION ALL
            SELECT 'social_published', count(*)
            FROM studio.social_publications
            WHERE status = 'Published' AND published_at >= {start} AND published_at < {end}
            UNION ALL
            SELECT 'zernio_accounts', count(*) FROM (
                SELECT zernio_account_id FROM assistant.zernio_accounts
                UNION
                SELECT zernio_account_id FROM studio.zernio_social_accounts
            ) accounts
            UNION ALL
            SELECT 'studio_upload_bytes', COALESCE(sum(size_bytes), 0)::bigint FROM (
                SELECT size_bytes FROM studio.draft_photos WHERE status = 'Ready'
                UNION ALL
                SELECT size_bytes FROM studio.draft_voice_notes WHERE status = 'Ready'
            ) uploads
            """).ToListAsync(cancellationToken);

        return TypedResults.Ok(new AdminCostUsageResponse(key, ai, providers, signals));
    }

    private static async Task<Results<Ok<AdminProviderCostRow>, ValidationProblem, NotFound>> SetCost(
        string month, string provider, SetProviderCostRequest request, IPlatformDb platformDb, AuditLog audit,
        TimeProvider time, CancellationToken cancellationToken)
    {
        if (!Providers.Contains(provider, StringComparer.Ordinal))
        {
            return TypedResults.NotFound();
        }

        if (!TryMonth(month, time, out var start, out _))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["month"] = [ValidationCodes.OutOfRange] });
        }

        if (request.AmountUsd is { } amount && (amount < 0 || amount > 9_999_999_999.99m || decimal.Round(amount, 2) != amount))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["amountUsd"] = [ValidationCodes.OutOfRange] });
        }

        var key = MonthKey(start);
        await using var db = platformDb.Create();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var now = time.GetUtcNow();
        var previous = await db.ProviderCosts.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Month == key && c.Provider == provider, cancellationToken);
        if (request.AmountUsd is { } value)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO core.provider_costs (month, provider, amount_usd, updated_at)
                VALUES ({key}, {provider}, {value}, {now})
                ON CONFLICT (month, provider) DO UPDATE
                SET amount_usd = EXCLUDED.amount_usd, updated_at = EXCLUDED.updated_at
                """, cancellationToken);
        }
        else
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM core.provider_costs WHERE month = {key} AND provider = {provider}
                """, cancellationToken);
        }

        audit.Record(db, "admin.provider_cost_updated", "provider_cost", key + "/" + provider,
            before: new { amountUsd = previous?.AmountUsd }, after: new { request.AmountUsd }, byPlatformAdmin: true);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.Ok(new AdminProviderCostRow(provider, request.AmountUsd, request.AmountUsd.HasValue ? now : null));
    }
}
