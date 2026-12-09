using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BaytReel.Core.Ai;
using BaytReel.Core.Checks;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Listings;
using BaytReel.Core.Verticals;
using BaytReel.Fix.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BaytReel.Fix.AiReview;

public sealed record SubmitAiReview(Guid RunId);

/// <param name="Check">How many times the batch was checked; the wait between checks grows with it.</param>
public sealed record CollectAiReview(Guid RunId, int Check);

/// <summary>
/// Picks the listings to review and sends them as one batch per vertical (job <c>fix.submit_ai_review</c>). A listing
/// already reviewed unchanged with the same prompt is left out, so a second run only costs what changed.
/// </summary>
public sealed class SubmitAiReviewHandler(
    CoreDbContext core,
    FixDbContext fix,
    IAiService ai,
    VerticalRegistry verticals,
    IJobQueue jobs,
    TimeProvider time,
    ILogger<SubmitAiReviewHandler> logger) : IJobHandler<SubmitAiReview>
{
    public const string JobType = "fix.submit_ai_review";

    public async Task HandleAsync(SubmitAiReview payload, JobContext context, CancellationToken cancellationToken)
    {
        var run = await fix.AiReviewRuns.SingleOrDefaultAsync(r => r.Id == payload.RunId, cancellationToken)
            ?? throw new PermanentJobFailureException("The AI review run doesn't exist.");
        if (run.Status != AiReviewStatus.Queued)
        {
            return;
        }

        var reviewed = await fix.AiReviewedListings.AsNoTracking()
            .Where(r => r.PromptVersion == ListingReviewTask.PromptVersion)
            .ToDictionaryAsync(r => r.ListingId, r => r.ContentHash, cancellationToken);
        var active = await core.Listings.AsNoTracking()
            .Where(l => l.Status == ListingStatus.Active)
            .OrderBy(l => l.Id)
            .ToListAsync(cancellationToken);
        await AiReviewFields.ResolveUncarriedAsync(core, await AiReviewFields.InUseAsync(core, cancellationToken), time.GetUtcNow(), cancellationToken);
        var changed = active.Where(l => reviewed.GetValueOrDefault(l.Id) != l.ContentHash).ToList();
        var listings = changed.Take(run.Limit ?? int.MaxValue).ToList();
        run.Unchanged = active.Count - changed.Count;
        run.Listings = listings.Count;
        if (listings.Count == 0)
        {
            run.Status = AiReviewStatus.Done;
            run.CompletedAt = time.GetUtcNow();
            await fix.SaveChangesAsync(cancellationToken);
            return;
        }

        var ids = listings.Select(l => l.Id).ToList();
        var reported = (await core.Findings.AsNoTracking()
                .Where(f => ids.Contains(f.ListingId) && f.Status != FindingStatus.Resolved && f.Source == FindingSource.Rule)
                .Select(f => new { f.ListingId, f.CheckCode, f.Field })
                .ToListAsync(cancellationToken))
            .ToLookup(f => f.ListingId);

        var batches = new List<string>();
        try
        {
            foreach (var group in listings.GroupBy(l => l.Vertical))
            {
                var vertical = verticals.Get(group.Key);
                var requests = group
                    .Select(l => new AiBatchRequest(l.Id.ToString("N"), Request(l, vertical, reported[l.Id].Select(f => (f.CheckCode, f.Field)))))
                    .ToList();
                var batchId = await ai.SubmitBatchAsync(ListingReviewTask.For(vertical), "listing", requests, cancellationToken);
                batches.Add($"{group.Key}={batchId}");
            }
        }
        catch (AiBudgetExceededException)
        {
            Fail(run, "ai_budget_exceeded");
        }
        catch (AiUnavailableException ex)
        {
            logger.LogWarning(ex, "AI review run {RunId} couldn't be sent: {Code}", run.Id, ex.Code);
            Fail(run, "ai_unavailable");
        }

        if (run.Status == AiReviewStatus.Failed && batches.Count == 0)
        {
            await fix.SaveChangesAsync(cancellationToken);
            return;
        }

        // Whatever was sent is collected, even if a later vertical's batch failed.
        run.Status = AiReviewStatus.Submitted;
        run.Error = null;
        run.BatchId = string.Join(',', batches);
        run.SubmittedAt = time.GetUtcNow();
        await fix.SaveChangesAsync(cancellationToken);
        await CollectAiReviewHandler.ScheduleAsync(jobs, run.Id, 1, time, cancellationToken);
    }

    private void Fail(AiReviewRun run, string error)
    {
        run.Status = AiReviewStatus.Failed;
        run.Error = error;
        run.CompletedAt = time.GetUtcNow();
    }

    /// <summary>
    /// The listing for the model: field names and allowed values (ours) in the task text, the listing's own content
    /// (untrusted) in data blocks. Rule findings already open are named so the AI doesn't repeat them.
    /// </summary>
    internal static AiRequest Request(Listing listing, VerticalDefinition vertical, IEnumerable<(string Code, string? Field)> reported)
    {
        var fields = new StringBuilder("Review this listing. Its fields:\n");
        fields.Append("- title, deal_type (one of: ").Append(string.Join(", ", vertical.DealTypes)).Append("), category, price_amount (whole number), location\n");
        foreach (var attribute in vertical.Attributes)
        {
            fields.Append("- attributes.").Append(attribute.Name).Append(" (").Append(attribute.Kind.ToString().ToLowerInvariant());
            if (attribute.AllowedValues.Count > 0)
            {
                fields.Append(": ").Append(string.Join(", ", attribute.AllowedValues));
            }

            fields.Append(")\n");
        }

        var already = reported.Select(r => r.Field is null ? r.Code : $"{r.Code} on {r.Field}").ToList();
        fields.Append("\nAlready reported (don't repeat): ").Append(already.Count == 0 ? "nothing" : string.Join("; ", already));

        var values = new Dictionary<string, object?>
        {
            ["deal_type"] = listing.DealType,
            ["category"] = listing.Category,
            ["price_amount"] = listing.PriceAmount,
            ["price_currency"] = listing.PriceCurrency,
            ["location"] = listing.Location,
        };
        foreach (var attribute in vertical.Attributes)
        {
            values["attributes." + attribute.Name] = listing.Attributes.TryGetValue(attribute.Name, out var value) ? value : null;
        }

        return new AiRequest
        {
            Task = fields.ToString(),
            Related = new AiRelated("listing", listing.Id.ToString()),
            Data =
            [
                new AiData("listing", JsonSerializer.Serialize(values)),
                new AiData("title", listing.Title ?? ""),
                new AiData("description", listing.Description ?? ""),
            ],
        };
    }
}

/// <summary>
/// Waits for the batch and stores what it found (job <c>fix.collect_ai_review</c>): checks again later while the AI is
/// still answering, then turns the answers that pass <see cref="ListingReviewRules"/> into <c>likely</c> findings and
/// reconciles them with the listing's earlier AI findings, as <see cref="CheckRunner"/> does for rules. Rejected and
/// accepted findings are never raised again.
/// </summary>
public sealed class CollectAiReviewHandler(
    CoreDbContext core,
    FixDbContext fix,
    IAiService ai,
    VerticalRegistry verticals,
    IJobQueue jobs,
    TimeProvider time,
    ILogger<CollectAiReviewHandler> logger) : IJobHandler<CollectAiReview>
{
    public const string JobType = "fix.collect_ai_review";

    /// <summary>About a day and a half of checks; batches end within 24 hours.</summary>
    internal const int MaxChecks = 60;

    internal static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(30);

    internal static Task ScheduleAsync(IJobQueue jobs, Guid runId, int check, TimeProvider time, CancellationToken cancellationToken)
    {
        var wait = TimeSpan.FromMinutes(Math.Min(Math.Pow(2, check - 1), MaxWait.TotalMinutes));
        return jobs.EnqueueAsync(new CollectAiReview(runId, check),
            new EnqueueOptions { IdempotencyKey = $"fix-ai-review-collect-{runId:N}-{check}", RunAfter = time.GetUtcNow() + wait }, cancellationToken);
    }

    public async Task HandleAsync(CollectAiReview payload, JobContext context, CancellationToken cancellationToken)
    {
        var run = await fix.AiReviewRuns.SingleOrDefaultAsync(r => r.Id == payload.RunId, cancellationToken)
            ?? throw new PermanentJobFailureException("The AI review run doesn't exist.");
        if (run.Status != AiReviewStatus.Submitted || run.BatchId is null)
        {
            return;
        }

        var batches = run.BatchId.Split(',').Select(b => b.Split('=', 2)).Select(p => (Vertical: p[0], Id: p[1])).ToList();
        foreach (var batch in batches)
        {
            if (!await ai.IsBatchEndedAsync(batch.Id, cancellationToken))
            {
                if (payload.Check >= MaxChecks)
                {
                    run.Status = AiReviewStatus.Failed;
                    run.Error = "batch_expired";
                    run.CompletedAt = time.GetUtcNow();
                    await fix.SaveChangesAsync(cancellationToken);
                    return;
                }

                await ScheduleAsync(jobs, run.Id, payload.Check + 1, time, cancellationToken);
                return;
            }
        }

        var answers = new Dictionary<Guid, ListingReviewAnswer?>();
        foreach (var batch in batches)
        {
            var task = ListingReviewTask.For(verticals.Get(batch.Vertical));
            await foreach (var result in ai.BatchResultsAsync(task, batch.Id, "listing", cancellationToken))
            {
                if (Guid.TryParseExact(result.CustomId, "N", out var listingId))
                {
                    answers[listingId] = result.Output;
                }
            }
        }

        var ids = answers.Keys.ToList();
        var listings = await core.Listings.AsNoTracking().Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, cancellationToken);
        var reported = (await core.Findings.AsNoTracking()
                .Where(f => ids.Contains(f.ListingId) && f.Status != FindingStatus.Resolved && f.Source == FindingSource.Rule && f.Field != null)
                .Select(f => new { f.ListingId, f.Field })
                .ToListAsync(cancellationToken))
            .GroupBy(f => f.ListingId)
            .ToDictionary(g => g.Key, g => (IReadOnlySet<string>)g.Select(f => f.Field!).ToHashSet(StringComparer.Ordinal));
        var existing = (await core.Findings
                .Where(f => ids.Contains(f.ListingId) && f.Source == FindingSource.Ai)
                .ToListAsync(cancellationToken))
            .ToLookup(f => f.ListingId);

        var inUse = await AiReviewFields.InUseAsync(core, cancellationToken);
        var now = time.GetUtcNow();
        await using var transaction = await core.BeginSharedTransactionAsync(fix, cancellationToken);
        var (raised, failed) = (0, 0);
        foreach (var (listingId, answer) in answers)
        {
            if (!listings.TryGetValue(listingId, out var listing))
            {
                continue;
            }

            if (answer is null)
            {
                failed++;
                continue;
            }

            var drafts = ListingReviewRules.Check(listing, answer, verticals.Get(listing.Vertical), reported.GetValueOrDefault(listingId) ?? new HashSet<string>(), inUse);
            var produced = new HashSet<string>(StringComparer.Ordinal);
            foreach (var draft in drafts)
            {
                var fingerprint = Fingerprint(draft);
                produced.Add(fingerprint);
                var same = existing[listingId].FirstOrDefault(f => f.Fingerprint == fingerprint);
                if (same is not null)
                {
                    // Still found: an open one stays as it is; a rejected or accepted one isn't raised again.
                    continue;
                }

                core.Findings.Add(new Finding
                {
                    Id = Guid.CreateVersion7(now),
                    ListingId = listingId,
                    CheckCode = draft.Code,
                    CheckVersion = Version,
                    Kind = draft.Kind,
                    Severity = draft.Severity,
                    Source = FindingSource.Ai,
                    Field = draft.Field,
                    CurrentValue = Cut(draft.CurrentValue),
                    SuggestedValue = Cut(draft.SuggestedValue),
                    Params = new Dictionary<string, string> { ["quote"] = Cut(draft.Quote)! },
                    Evidence = new Dictionary<string, JsonElement> { ["quote"] = JsonSerializer.SerializeToElement(draft.Quote) },
                    Fingerprint = fingerprint,
                    CreatedAt = now,
                });
                raised++;
            }

            // The listing was reviewed again: what the AI no longer finds is resolved.
            foreach (var stale in existing[listingId].Where(f => f.Status == FindingStatus.Open && !produced.Contains(f.Fingerprint)))
            {
                stale.Status = FindingStatus.Resolved;
                stale.ClosedAt = now;
            }

            var mark = await fix.AiReviewedListings.SingleOrDefaultAsync(r => r.ListingId == listingId, cancellationToken);
            if (mark is null)
            {
                fix.AiReviewedListings.Add(mark = new AiReviewedListing
                {
                    ListingId = listingId, ContentHash = listing.ContentHash, PromptVersion = ListingReviewTask.PromptVersion,
                });
            }

            mark.ContentHash = listing.ContentHash;
            mark.PromptVersion = ListingReviewTask.PromptVersion;
            mark.RunId = run.Id;
            mark.ReviewedAt = now;
        }

        run.Raised = raised;
        run.Failed = failed;
        run.Status = AiReviewStatus.Done;
        run.CompletedAt = now;
        await core.SaveChangesAsync(cancellationToken);
        await fix.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("AI review run {RunId}: {Listings} listings, {Raised} findings raised, {Failed} without an answer",
            run.Id, answers.Count, raised, failed);
    }

    /// <summary>The prompt version's number: a new prompt raises its findings afresh.</summary>
    internal static int Version => int.Parse(ListingReviewTask.PromptVersion.TrimStart('v'), System.Globalization.CultureInfo.InvariantCulture);

    internal static string Fingerprint(AiFindingDraft draft) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{draft.Code}|{Version}|{draft.Field}|{draft.SuggestedValue}")));

    private static string? Cut(string? value) => value is { Length: > 1000 } ? value[..1000] : value;
}

/// <summary>Which optional fields the agency's listings can have (<see cref="FieldsInUse"/>), for the AI review's missing-detail filter.</summary>
internal static class AiReviewFields
{
    public static async Task<IReadOnlySet<string>> InUseAsync(CoreDbContext core, CancellationToken cancellationToken)
    {
        var attributes = await core.Listings.AsNoTracking().Where(l => l.Status == ListingStatus.Active)
            .Select(l => l.Attributes).ToListAsync(cancellationToken);
        var sources = await core.ListingSources.AsNoTracking().ToListAsync(cancellationToken);
        return FieldsInUse.Of(attributes.Select(a => ((IEnumerable<string>)a.Keys, true)), sources);
    }

    /// <summary>
    /// Resolves open AI "missing detail" findings for fields the agency's listings can't have, such as ones raised
    /// before this filter existed. Nothing on a listing changes.
    /// </summary>
    public static async Task ResolveUncarriedAsync(CoreDbContext core, IReadOnlySet<string> inUse, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var open = await core.Findings
            .Where(f => f.Source == FindingSource.Ai && f.Status == FindingStatus.Open && f.CheckCode == ListingReviewRules.MissingDetail)
            .ToListAsync(cancellationToken);
        var stale = open.Where(f => f.Field is not null && !FieldsInUse.Covers(inUse, f.Field)).ToList();
        foreach (var finding in stale)
        {
            finding.Status = FindingStatus.Resolved;
            finding.ClosedAt = now;
        }

        if (stale.Count > 0)
        {
            await core.SaveChangesAsync(cancellationToken);
        }
    }
}
