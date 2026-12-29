using System.Security.Cryptography;
using System.Text;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Listings;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Verticals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Checks;

/// <summary>Payload of the check job: all of the current agency's listings. Enqueued after each sync.</summary>
public sealed record CheckListings(Guid? SyncRunId = null);

public sealed record CheckRunResult(int Checked, int Raised, int Kept, int Resolved);

/// <summary>
/// Runs the deterministic rules over the agency's listings (architecture §4.8) and reconciles
/// findings: the same finding (by fingerprint) stays open, a finding no longer produced is resolved,
/// and a finding a reviewer rejected or accepted is not raised again. Nothing on a listing changes.
/// </summary>
public sealed class CheckRunner(
    CoreDbContext db,
    IEnumerable<IListingRule> rules,
    VerticalRegistry verticals,
    ITenantContext tenant,
    TimeProvider time,
    IOptions<CheckOptions> options,
    ILogger<CheckRunner> logger) : IJobHandler<CheckListings>
{
    public const string JobType = "core.check_listings";

    /// <summary>Listings the rules look at; findings on others (removed, draft) are resolved.</summary>
    private static readonly ListingStatus[] Checked = [ListingStatus.Active, ListingStatus.PossiblyRemoved];

    public async Task HandleAsync(CheckListings payload, JobContext context, CancellationToken cancellationToken) =>
        await RunAsync(cancellationToken);

    public async Task<CheckRunResult> RunAsync(CancellationToken cancellationToken)
    {
        var agencyId = tenant.AgencyId ?? throw new InvalidOperationException("Checks run for an agency.");
        var now = time.GetUtcNow();
        var listings = await db.Listings.AsNoTracking().AsSplitQuery().Include(l => l.Photos)
            .Where(l => Checked.Contains(l.Status))
            .ToListAsync(cancellationToken);
        var sources = await db.ListingSources.AsNoTracking().ToListAsync(cancellationToken);
        var links = await db.Set<SourceListing>().AsNoTracking().ToListAsync(cancellationToken);
        var outdatedAfter = await db.AgencyProfiles.AsNoTracking().Select(p => (int?)p.OutdatedAfterMonths).SingleOrDefaultAsync(cancellationToken);
        var context = BuildContext(listings, verticals, options.Value, now, sources, outdatedAfter ?? Features.Agencies.AgencyProfile.DefaultOutdatedAfterMonths, links);
        var byVertical = rules.ToLookup(r => r.Vertical);

        // Rule findings that block re-raising: open ones are kept or resolved, closed-by-a-person ones are skipped.
        var existing = await db.Set<Finding>()
            .Where(f => f.Source == FindingSource.Rule
                && (f.Status == FindingStatus.Open || f.Status == FindingStatus.Rejected || f.Status == FindingStatus.Accepted))
            .ToListAsync(cancellationToken);
        var byKey = existing.GroupBy(f => (f.ListingId, f.Fingerprint)).ToDictionary(g => g.Key, g => g.ToList());
        var produced = new HashSet<Guid>();
        var missingSuggestions = new HashSet<(Guid ListingId, string Field, string Value)>();
        int raised = 0, kept = 0;

        foreach (var listing in listings)
        {
            foreach (var rule in byVertical[listing.Vertical])
            {
                foreach (var proposed in rule.Check(listing, context))
                {
                    // The shared evidence step: the vertical reads everything known about the listing first.
                    var reviewed = verticals.Exists(listing.Vertical) ? verticals.Get(listing.Vertical).Review(listing, rule.Code, proposed) : proposed;
                    if (reviewed is not { } draft)
                    {
                        continue;
                    }

                    if ((rule.Code is "missing_field" or "detail_in_text") && draft.Field is { } field
                        && verticals.Exists(listing.Vertical)
                        && !MissingInformation.CanReport(listing, field, verticals.Get(listing.Vertical),
                            context.FieldsByListing!.GetValueOrDefault(listing.Id)))
                    {
                        continue;
                    }

                    // Prefer the free, current rule's evidence to an earlier AI suggestion of the same value.
                    if ((rule.Code is "missing_field" or "detail_in_text") && draft.Field is { } missingField
                        && draft.SuggestedValue is { } missingValue)
                    {
                        missingSuggestions.Add((listing.Id, missingField, missingValue));
                    }

                    var fingerprint = Fingerprint(rule, draft);
                    if (byKey.TryGetValue((listing.Id, fingerprint), out var matches))
                    {
                        foreach (var match in matches)
                        {
                            produced.Add(match.Id);
                            if (match.Status == FindingStatus.Open)
                            {
                                // Same finding; the numbers in its explanation may have moved.
                                match.CurrentValue = Clip(draft.CurrentValue);
                                match.Params = draft.Params;
                                match.Evidence = draft.Evidence;
                                match.Confidence = draft.Confidence;
                                kept++;
                            }
                        }

                        continue;
                    }

                    var finding = new Finding
                    {
                        AgencyId = agencyId,
                        Id = Guid.CreateVersion7(),
                        ListingId = listing.Id,
                        CheckCode = rule.Code,
                        CheckVersion = rule.Version,
                        Kind = draft.Kind,
                        Severity = draft.Severity,
                        Field = draft.Field,
                        CurrentValue = Clip(draft.CurrentValue),
                        SuggestedValue = draft.Kind == FindingKind.Verify ? null : Clip(draft.SuggestedValue),
                        Params = draft.Params,
                        Evidence = draft.Evidence,
                        Confidence = draft.Confidence,
                        Fingerprint = fingerprint,
                        CreatedAt = now,
                    };
                    db.Add(finding);
                    byKey[(listing.Id, fingerprint)] = [finding];
                    produced.Add(finding.Id);
                    raised++;
                }
            }
        }

        var resolved = 0;
        foreach (var finding in existing.Where(f => f.Status == FindingStatus.Open && !produced.Contains(f.Id)))
        {
            finding.Status = FindingStatus.Resolved;
            finding.ClosedAt = now;
            resolved++;
        }

        resolved += await MissingInformation.ResolveStaleAsync(db, listings, context.FieldsByListing!, verticals, now, cancellationToken, missingSuggestions);
        var fieldReview = await ReconcileAiFieldConflictsAsync(listings, now, cancellationToken);
        resolved += fieldReview.Resolved;
        raised += fieldReview.Raised;
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Checked {Count} listings: {Raised} raised, {Kept} kept, {Resolved} resolved", listings.Count, raised, kept, resolved);
        return new CheckRunResult(listings.Count, raised, kept, resolved);
    }

    /// <summary>Reconcile previously generated payment-term and property-type proposals with the same free evidence check.
    /// Close a misleading proposal; if the evidence supports a different value, raise it under its own fingerprint.
    /// No reviewed decision or listing is changed, and no AI call is needed.</summary>
    private async Task<(int Raised, int Resolved)> ReconcileAiFieldConflictsAsync(
        IReadOnlyList<Listing> listings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var byId = listings.ToDictionary(l => l.Id);
        var existing = await db.Findings.Where(f => f.Source == FindingSource.Ai
            && f.CheckCode == "ai_mismatch" && (f.Field == "attributes.payment_terms"
                || f.Field == "attributes.property_type" || f.Field == "category")).ToListAsync(cancellationToken);
        var fingerprints = existing.Select(f => (f.ListingId, f.Fingerprint)).ToHashSet();
        int raised = 0, resolved = 0;
        foreach (var finding in existing.Where(f => f.Status == FindingStatus.Open))
        {
            if (!byId.TryGetValue(finding.ListingId, out var listing) || !verticals.Exists(listing.Vertical))
            {
                continue;
            }

            var draft = new FindingDraft(finding.Kind, finding.Severity)
            {
                Field = finding.Field,
                CurrentValue = finding.CurrentValue,
                SuggestedValue = finding.SuggestedValue,
                Params = finding.Params,
                Evidence = finding.Evidence,
            };
            var reviewed = verticals.Get(listing.Vertical).Review(listing, finding.CheckCode, draft);
            if (reviewed is not null && reviewed.SuggestedValue == finding.SuggestedValue)
            {
                continue;
            }

            finding.Status = FindingStatus.Resolved;
            finding.ClosedAt = now;
            resolved++;
            if (reviewed?.SuggestedValue is not { } value)
            {
                continue;
            }

            var fingerprint = Fingerprint(finding.CheckCode, finding.CheckVersion, finding.Field, value);
            if (!fingerprints.Add((finding.ListingId, fingerprint)))
            {
                continue;
            }

            db.Findings.Add(new Finding
            {
                AgencyId = finding.AgencyId,
                Id = Guid.CreateVersion7(),
                ListingId = finding.ListingId,
                CheckCode = finding.CheckCode,
                CheckVersion = finding.CheckVersion,
                Source = FindingSource.Ai,
                Kind = reviewed.Kind,
                Severity = finding.Severity,
                Field = finding.Field,
                CurrentValue = reviewed.CurrentValue,
                SuggestedValue = value,
                Params = new(finding.Params),
                Evidence = new() { ["quote"] = System.Text.Json.JsonSerializer.SerializeToElement(finding.Params.GetValueOrDefault("quote")) },
                Fingerprint = fingerprint,
                CreatedAt = now,
            });
            raised++;
        }

        return (raised, resolved);
    }

    /// <summary>Agency-wide statistics from the active listings.</summary>
    internal static CheckContext BuildContext(
        IReadOnlyList<Listing> listings, VerticalRegistry verticals, CheckOptions options, DateTimeOffset now,
        IReadOnlyList<ListingSource>? sources = null, int outdatedAfterMonths = Features.Agencies.AgencyProfile.DefaultOutdatedAfterMonths,
        IReadOnlyList<SourceListing>? links = null)
    {
        var active = listings.Where(l => l.Status == ListingStatus.Active).ToList();
        var perSize = new Dictionary<string, List<double>>();
        var prices = new Dictionary<string, List<double>>();
        foreach (var l in active)
        {
            if (l.PriceAmount is not > 0 || l.DealType is null)
            {
                continue;
            }

            var key = CheckContext.GroupKey(l);
            Add(prices, key, l.PriceAmount.Value);
            if (verticals.Exists(l.Vertical) && verticals.Get(l.Vertical).SizeAttribute is { } sizeName
                && l.Attributes.TryGetValue(sizeName, out var s) && s.ValueKind == System.Text.Json.JsonValueKind.Number
                && s.TryGetInt64(out var size) && size > 0)
            {
                Add(perSize, key, (double)l.PriceAmount.Value / size);
            }
        }

        return new CheckContext
        {
            Now = now,
            Options = options,
            ListingsByRef = active.Where(l => l.Ref is not null)
                .GroupBy(l => l.Ref!)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<Guid>)g.Select(l => l.Id).ToList()),
            CoverPhotoUse = active.Select(CheckContext.CoverKey).OfType<string>()
                .GroupBy(k => k).ToDictionary(g => g.Key, g => g.Count()),
            PricePerSize = perSize.ToDictionary(p => p.Key, p =>
            {
                var median = Median(p.Value);
                // 1.4826 × MAD estimates the standard deviation for normal data.
                return (median, 1.4826 * Median(p.Value.Select(v => Math.Abs(v - median)).ToList()), p.Value.Count);
            }),
            Prices = prices.ToDictionary(p => p.Key, p => (Median(p.Value), p.Value.Count)),
            DuplicateGroups = NearDuplicates.Find(active, verticals, options),
            FieldsInUse = links is null ? Checks.FieldsInUse.Of(listings, sources) : new HashSet<string>(),
            FieldsByListing = links is null ? null : Checks.FieldsInUse.ForListings(listings, sources ?? [], links),
            Active = active,
            OutdatedAfterMonths = outdatedAfterMonths,
        };

        static void Add(Dictionary<string, List<double>> groups, string key, double value)
        {
            if (!groups.TryGetValue(key, out var list))
            {
                groups[key] = list = [];
            }

            list.Add(value);
        }
    }

    internal static double Median(List<double> values)
    {
        values.Sort();
        var mid = values.Count / 2;
        return values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2;
    }

    /// <summary>"The same finding" across runs: rule, rule version, field, suggestion and the draft's key, if any.</summary>
    internal static string Fingerprint(IListingRule rule, FindingDraft draft) =>
        Fingerprint(rule.Code, rule.Version, draft.Field, draft.SuggestedValue, draft.Key);

    public static string Fingerprint(string code, int version, string? field, string? suggestedValue, string? key = null) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{code}|{version}|{field}|{suggestedValue}" + (key is null ? "" : $"|{key}"))));

    private static string? Clip(string? value) => value is { Length: > 1000 } ? value[..1000] : value;
}
