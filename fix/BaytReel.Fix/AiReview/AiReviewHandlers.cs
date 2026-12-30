using System.Text;
using System.Text.Json;
using BaytReel.Core.Ai;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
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
        var current = await core.Listings.AsNoTracking()
            .Where(l => l.Status == ListingStatus.Active || l.Status == ListingStatus.PossiblyRemoved)
            .OrderBy(l => l.Id)
            .ToListAsync(cancellationToken);
        var catalog = await AiReviewFields.InUseAsync(core, cancellationToken, current);
        if (await MissingInformation.ResolveStaleAsync(core, current, catalog, verticals, time.GetUtcNow(), cancellationToken) > 0)
        {
            await core.SaveChangesAsync(cancellationToken);
        }

        var active = current.Where(l => l.Status == ListingStatus.Active).ToList();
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
                    .Select(l => new AiBatchRequest(l.Id.ToString("N"), Request(l, vertical, reported[l.Id].Select(f => (f.CheckCode, f.Field)), catalog[l.Id])))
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
    internal static AiRequest Request(Listing listing, VerticalDefinition vertical, IEnumerable<(string Code, string? Field)> reported,
        IReadOnlySet<string>? supported = null)
    {
        var reviewFields = ListingReviewTask.Fields(vertical)
            .Where(f => supported is null || supported.Contains(f) || !MissingInformation.IsMissing(listing, f))
            .ToHashSet(StringComparer.Ordinal);
        var fields = new StringBuilder("Review this listing. Its fields:\n");
        foreach (var field in ListingReviewTask.CoreFields.Where(reviewFields.Contains))
        {
            fields.Append("- ").Append(field);
            if (field == "deal_type")
            {
                fields.Append(" (one of: ").Append(string.Join(", ", vertical.DealTypes)).Append(')');
            }

            fields.Append('\n');
        }

        foreach (var attribute in vertical.Attributes.Where(a => reviewFields.Contains("attributes." + a.Name)))
        {
            fields.Append("- attributes.").Append(attribute.Name).Append(" (").Append(attribute.Kind.ToString().ToLowerInvariant());
            if (attribute.AllowedValues.Count > 0)
            {
                fields.Append(": ").Append(string.Join(", ", attribute.AllowedValues));
            }

            fields.Append(")\n");
        }

        var missing = reviewFields.Where(f => MissingInformation.CanReport(listing, f, vertical, supported)).Order().ToArray();
        fields.Append("\nMissing_detail may ONLY be reported for these source-supported, applicable, empty fields: ")
            .Append(missing.Length == 0 ? "none" : string.Join(", ", missing))
            .Append(". No field outside this list is missing. A populated category/type already supplies the property type. Free text is not a separate field.");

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
        foreach (var field in ListingReviewTask.CoreFields.Where(f => !reviewFields.Contains(f)))
        {
            values.Remove(field);
        }

        foreach (var attribute in vertical.Attributes.Where(a => reviewFields.Contains("attributes." + a.Name)))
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
/// Waits for the batches and stores findings (job <c>fix.collect_ai_review</c>).
/// The first reader's answers pass <see cref="ListingReviewRules"/>. A second reader judges selected high-impact
/// or uncertain findings: disagree removes, agree keeps, unsure leaves a manual check without a suggested edit.
/// Low-risk findings and those without a usable second verdict retain their first-round result.
/// No new third-round batch is submitted; previously submitted rechecks can still finish.
/// Rejected and accepted findings are never raised again.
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

    internal static Task ScheduleAsync(IJobQueue jobs, Guid runId, int check, TimeProvider time, CancellationToken cancellationToken, int round = 1)
    {
        var wait = TimeSpan.FromMinutes(Math.Min(Math.Pow(2, check - 1), MaxWait.TotalMinutes));
        var key = round == 1 ? $"fix-ai-review-collect-{runId:N}-{check}" : $"fix-ai-review-collect-{runId:N}-r{round}-{check}";
        return jobs.EnqueueAsync(new CollectAiReview(runId, check), new EnqueueOptions { IdempotencyKey = key, RunAfter = time.GetUtcNow() + wait }, cancellationToken);
    }

    /// <summary>The first round's answers turned into proposed findings, per listing.</summary>
    private sealed class FirstRound
    {
        public Dictionary<Guid, ListingReviewAnswer?> Answers { get; } = [];

        public Dictionary<Guid, Listing> Listings { get; set; } = [];

        public Dictionary<Guid, IReadOnlySet<string>> Reported { get; set; } = [];

        public IReadOnlyDictionary<Guid, IReadOnlySet<string>> InUse { get; set; } = new Dictionary<Guid, IReadOnlySet<string>>();

        public Dictionary<Guid, List<AiFindingDraft>> Drafts { get; } = [];
    }

    public async Task HandleAsync(CollectAiReview payload, JobContext context, CancellationToken cancellationToken)
    {
        var run = await fix.AiReviewRuns.SingleOrDefaultAsync(r => r.Id == payload.RunId, cancellationToken)
            ?? throw new PermanentJobFailureException("The AI review run doesn't exist.");
        if (run.Status != AiReviewStatus.Submitted || run.BatchId is null)
        {
            return;
        }

        var waitingFor = run.Round switch { 2 => run.SecondBatchId, 3 => run.RecheckBatchId, _ => run.BatchId };
        if (waitingFor is null)
        {
            return;
        }

        foreach (var batch in Batches(waitingFor))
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

                await ScheduleAsync(jobs, run.Id, payload.Check + 1, time, cancellationToken, run.Round);
                return;
            }
        }

        var first = await ReadFirstRoundAsync(run, cancellationToken);
        var tally = new SecondRoundTally { Candidates = first.Drafts.Values.Sum(d => d.Count) };
        if (run.Round == 1)
        {
            run.Candidates = tally.Candidates;
            if (tally.Candidates > 0 && await SubmitSecondAsync(run, first, cancellationToken) is { } secondBatches)
            {
                run.SecondBatchId = secondBatches;
                run.Round = 2;
                await fix.SaveChangesAsync(cancellationToken);
                await ScheduleAsync(jobs, run.Id, 1, time, cancellationToken, 2);
                return;
            }

            // Nothing to judge, or the second reader can't be reached: the first round's findings stand.
            run.SecondUnjudged = tally.Candidates;
            await FinishAsync(run, first, first.Drafts.ToDictionary(d => d.Key, d => d.Value.Select(x => new ReviewedDraft(x, null)).ToList()), cancellationToken);
            return;
        }

        var verdicts = await ReadJudgmentsAsync(run, first, cancellationToken);
        var unsure = verdicts.ToDictionary(v => v.Key, v => v.Value.Where(x => x.Verdict == SecondVerdict.Unsure).ToList());
        if (run.Round == 2)
        {
            run.SecondAgreed = verdicts.Values.Sum(v => v.Count(x => x.Verdict == SecondVerdict.Agree));
            run.SecondRemoved = verdicts.Values.Sum(v => v.Count(x => x.Verdict == SecondVerdict.Disagree));
            run.SecondUnsure = unsure.Values.Sum(v => v.Count);
            run.SecondUnjudged = verdicts.Values.Sum(v => v.Count(x => x.Verdict == SecondVerdict.Unjudged));
            // No paid third round. Leave doubts for staff to check, without an AI-proposed change.
            await FinishAsync(run, first, Decided(run, verdicts, null, null), cancellationToken);
            return;
        }

        var rechecks = await ReadRechecksAsync(run, first, cancellationToken);
        await FinishAsync(run, first, Decided(run, verdicts, rechecks, first), cancellationToken);
    }

    /// <summary>
    /// The findings that stay after the second reader (and the recheck, when there is one), with their notes. A removed
    /// finding is not in the result. The recheck's outcomes are counted on <paramref name="run"/>.
    /// </summary>
    private Dictionary<Guid, List<ReviewedDraft>> Decided(AiReviewRun run, Dictionary<Guid, List<(AiFindingDraft Draft, SecondVerdict Verdict, string Reason)>> verdicts,
        Dictionary<Guid, RecheckAnswer?>? rechecks, FirstRound? first)
    {
        var result = new Dictionary<Guid, List<ReviewedDraft>>();
        foreach (var (listingId, judged) in verdicts)
        {
            var kept = new List<ReviewedDraft>();
            foreach (var (draft, verdict, reason) in judged)
            {
                switch (verdict)
                {
                    case SecondVerdict.Agree:
                        kept.Add(new ReviewedDraft(draft, new SecondNote("agree", reason)));
                        break;
                    case SecondVerdict.Unjudged:
                        kept.Add(new ReviewedDraft(draft, null));
                        break;
                    case SecondVerdict.Unsure when rechecks is null:
                        kept.Add(new ReviewedDraft(draft with { Kind = FindingKind.Verify, SuggestedValue = null },
                            new SecondNote("unsure", reason), draft));
                        break;
                    case SecondVerdict.Unsure when rechecks is not null && first is not null && first.Listings.TryGetValue(listingId, out var listing):
                        var (result1, decision, why) = SecondReview.Rechecked(listing, verticals.Get(listing.Vertical), draft,
                            rechecks.GetValueOrDefault(listingId), first.Reported.GetValueOrDefault(listingId) ?? new HashSet<string>(), first.InUse.GetValueOrDefault(listingId) ?? new HashSet<string>());
                        if (result1 is null)
                        {
                            run.RecheckDropped++;
                        }
                        else
                        {
                            kept.Add(new ReviewedDraft(result1, new SecondNote("unsure", reason, decision, why)));
                            if (decision == "change")
                            {
                                run.RecheckChanged++;
                            }
                            else
                            {
                                run.RecheckKept++;
                            }
                        }

                        break;
                }
            }

            result[listingId] = kept;
        }

        return result;
    }

    private static List<(string Vertical, string Id)> Batches(string ids) =>
        ids.Split(',').Select(b => b.Split('=', 2)).Select(p => (Vertical: p[0], Id: p[1])).ToList();

    /// <summary>The first round's answers, checked by code into proposed findings.</summary>
    private async Task<FirstRound> ReadFirstRoundAsync(AiReviewRun run, CancellationToken cancellationToken)
    {
        var first = new FirstRound();
        foreach (var batch in Batches(run.BatchId!))
        {
            var task = ListingReviewTask.For(verticals.Get(batch.Vertical));
            await foreach (var result in ai.BatchResultsAsync(task, batch.Id, "listing", cancellationToken))
            {
                if (Guid.TryParseExact(result.CustomId, "N", out var listingId))
                {
                    first.Answers[listingId] = result.Output;
                }
            }
        }

        var ids = first.Answers.Keys.ToList();
        first.Listings = await core.Listings.AsNoTracking().Include(l => l.Photos).Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, cancellationToken);
        first.Reported = (await core.Findings.AsNoTracking()
                .Where(f => ids.Contains(f.ListingId) && f.Status != FindingStatus.Resolved && f.Source == FindingSource.Rule && f.Field != null)
                .Select(f => new { f.ListingId, f.Field })
                .ToListAsync(cancellationToken))
            .GroupBy(f => f.ListingId)
            .ToDictionary(g => g.Key, g => (IReadOnlySet<string>)g.Select(f => f.Field!).ToHashSet(StringComparer.Ordinal));
        first.InUse = await AiReviewFields.InUseAsync(core, cancellationToken);
        foreach (var (listingId, answer) in first.Answers)
        {
            if (answer is not null && first.Listings.TryGetValue(listingId, out var listing))
            {
                first.Drafts[listingId] = ListingReviewRules.Check(listing, answer, verticals.Get(listing.Vertical),
                    first.Reported.GetValueOrDefault(listingId) ?? new HashSet<string>(), first.InUse.GetValueOrDefault(listingId) ?? new HashSet<string>());
            }
        }

        return first;
    }

    /// <summary>Send one second-reader request per listing with at least one selected finding.</summary>
    private async Task<string?> SubmitSecondAsync(AiReviewRun run, FirstRound first, CancellationToken cancellationToken)
    {
        var batches = new List<string>();
        try
        {
            foreach (var group in first.Drafts.Where(d => first.Listings.ContainsKey(d.Key)).GroupBy(d => first.Listings[d.Key].Vertical))
            {
                var vertical = verticals.Get(group.Key);
                var requests = new List<AiBatchRequest>();
                foreach (var (listingId, drafts) in group)
                {
                    var selected = drafts.Where(SecondReview.NeedsJudgment).ToList();
                    if (selected.Count > 0)
                    {
                        requests.Add(new AiBatchRequest(listingId.ToString("N"), SecondReview.Request(first.Listings[listingId],
                            vertical, selected, supported: first.InUse.GetValueOrDefault(listingId) ?? new HashSet<string>())));
                    }
                }

                if (requests.Count > 0)
                {
                    batches.Add($"{group.Key}={await ai.SubmitBatchAsync(SecondReview.Judge, "listing", requests, cancellationToken)}");
                }
            }
        }
        catch (Exception ex) when (ex is AiBudgetExceededException or AiUnavailableException)
        {
            logger.LogWarning(ex, "AI review run {RunId}: second round couldn't be sent", run.Id);
        }

        return batches.Count == 0 ? null : string.Join(',', batches);
    }

    private async Task<Dictionary<Guid, List<(AiFindingDraft Draft, SecondVerdict Verdict, string Reason)>>> ReadJudgmentsAsync(
        AiReviewRun run, FirstRound first, CancellationToken cancellationToken)
    {
        var answers = new Dictionary<Guid, SecondReviewAnswer?>();
        foreach (var batch in Batches(run.SecondBatchId!))
        {
            await foreach (var result in ai.BatchResultsAsync(SecondReview.Judge, batch.Id, "listing", cancellationToken))
            {
                if (Guid.TryParseExact(result.CustomId, "N", out var listingId))
                {
                    answers[listingId] = result.Output;
                }
            }
        }

        return first.Drafts.ToDictionary(d => d.Key, d => SecondReview.Apply(d.Value, answers.GetValueOrDefault(d.Key)));
    }

    private async Task<Dictionary<Guid, RecheckAnswer?>> ReadRechecksAsync(AiReviewRun run, FirstRound first, CancellationToken cancellationToken)
    {
        var answers = new Dictionary<Guid, RecheckAnswer?>();
        foreach (var batch in Batches(run.RecheckBatchId!))
        {
            await foreach (var result in ai.BatchResultsAsync(SecondReview.Recheck, batch.Id, "listing", cancellationToken))
            {
                if (Guid.TryParseExact(result.CustomId, "N", out var listingId))
                {
                    answers[listingId] = result.Output;
                }
            }
        }

        return answers;
    }

    /// <summary>Stores what is left as findings and closes the run.</summary>
    private async Task FinishAsync(AiReviewRun run, FirstRound first, Dictionary<Guid, List<ReviewedDraft>> decided, CancellationToken cancellationToken)
    {
        var ids = first.Answers.Keys.ToList();
        var existing = (await core.Findings
                .Where(f => ids.Contains(f.ListingId) && f.Source == FindingSource.Ai)
                .ToListAsync(cancellationToken))
            .ToLookup(f => f.ListingId);

        var now = time.GetUtcNow();
        await using var transaction = await core.BeginSharedTransactionAsync(fix, cancellationToken);
        var (raised, failed) = (0, 0);
        foreach (var (listingId, answer) in first.Answers)
        {
            if (!first.Listings.TryGetValue(listingId, out var listing))
            {
                continue;
            }

            if (answer is null)
            {
                failed++;
                continue;
            }

            var produced = new HashSet<string>(StringComparer.Ordinal);
            foreach (var reviewed in decided.GetValueOrDefault(listingId) ?? [])
            {
                var draft = reviewed.Draft;
                // Keep the original proposal's identity when it is downgraded to a manual check.
                var fingerprint = Fingerprint(reviewed.OriginalDraft ?? draft);
                produced.Add(fingerprint);
                var same = existing[listingId].FirstOrDefault(f => f.Fingerprint == fingerprint);
                if (same is not null)
                {
                    // Never reopen a decided finding. An existing open proposal can be downgraded to a manual check.
                    if (same.Status == FindingStatus.Open && reviewed.OriginalDraft is not null)
                    {
                        same.Kind = FindingKind.Verify;
                        same.SuggestedValue = null;
                        same.Evidence = new Dictionary<string, JsonElement>(same.Evidence)
                        {
                            ["second_review"] = JsonSerializer.SerializeToElement(reviewed.Note, JsonDefaults.Options),
                        };
                    }

                    continue;
                }

                var evidence = new Dictionary<string, JsonElement> { ["quote"] = JsonSerializer.SerializeToElement(draft.Quote) };
                if (reviewed.Note is { } note)
                {
                    evidence["second_review"] = JsonSerializer.SerializeToElement(note, JsonDefaults.Options);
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
                    Evidence = evidence,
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
        logger.LogInformation(
            "AI review run {RunId}: {Listings} listings, {Candidates} findings proposed, {Removed} removed by the second reader, {Unsure} uncertain (legacy rechecks: {Kept} kept, {Changed} changed, {Dropped} dropped), {Raised} raised, {Failed} without an answer",
            run.Id, first.Answers.Count, run.Candidates, run.SecondRemoved, run.SecondUnsure, run.RecheckKept, run.RecheckChanged, run.RecheckDropped, raised, failed);
    }

    /// <summary>The prompt version's number: a new prompt raises its findings afresh.</summary>
    internal static int Version => int.Parse(ListingReviewTask.PromptVersion.TrimStart('v'), System.Globalization.CultureInfo.InvariantCulture);

    internal static string Fingerprint(AiFindingDraft draft) =>
        CheckRunner.Fingerprint(draft.Code, Version, draft.Field, draft.SuggestedValue);

    private static string? Cut(string? value) => value is { Length: > 1000 } ? value[..1000] : value;
}

/// <summary>Current source-specific field catalog, shared by all AI review rounds.</summary>
internal static class AiReviewFields
{
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlySet<string>>> InUseAsync(
        CoreDbContext core, CancellationToken cancellationToken, IReadOnlyList<Listing>? listings = null)
    {
        listings ??= await core.Listings.AsNoTracking()
            .Where(l => l.Status == ListingStatus.Active || l.Status == ListingStatus.PossiblyRemoved)
            .ToListAsync(cancellationToken);
        var sources = await core.ListingSources.AsNoTracking().ToListAsync(cancellationToken);
        var links = await core.Set<SourceListing>().AsNoTracking().ToListAsync(cancellationToken);
        return FieldsInUse.ForListings(listings, sources, links);
    }
}
