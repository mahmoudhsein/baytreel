using BaytReel.Core.Data;
using BaytReel.Core.Listings;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Verticals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Checks;

/// <summary>A rule's finding on a listing that is not stored yet.</summary>
public sealed record PreCheckFinding(string CheckCode, FindingKind Kind, string? Field, string? CurrentValue, string? SuggestedValue, Dictionary<string, string> Params);

/// <summary>An existing listing that looks like the candidate.</summary>
public sealed record PreCheckDuplicate(Guid ListingId, string? Ref, string? Title);

public sealed record PreCheckResult(IReadOnlyList<PreCheckFinding> Findings, IReadOnlyList<PreCheckDuplicate> Duplicates);

/// <summary>
/// Runs the shared rules and the duplicate search on a listing before it exists (Studio's Create listing, architecture §6.1).
/// It stores nothing and changes nothing; the candidate is compared with the agency's active listings. Missing-field checks
/// ask only for the fields the agency uses (<see cref="FieldsInUse"/>: its site's search filters and what its listings carry).
/// </summary>
public sealed class DraftPreCheck(CoreDbContext db, IEnumerable<IListingRule> rules, VerticalRegistry verticals, TimeProvider time, IOptions<CheckOptions> options)
{
    /// <param name="candidate">Not stored; its <see cref="Listing.Id"/> must be unused (or the stored listing it will update).</param>
    public async Task<PreCheckResult> RunAsync(Listing candidate, CancellationToken cancellationToken)
    {
        var others = await db.Listings.AsNoTracking().AsSplitQuery().Include(l => l.Photos)
            .Where(l => l.Status == ListingStatus.Active && l.Id != candidate.Id)
            .ToListAsync(cancellationToken);
        var sources = await db.ListingSources.AsNoTracking().ToListAsync(cancellationToken);
        candidate.Status = ListingStatus.Active;
        var all = others.Append(candidate).ToList();
        var context = CheckRunner.BuildContext(all, verticals, options.Value, time.GetUtcNow(), sources);

        var findings = new List<PreCheckFinding>();
        foreach (var rule in rules.Where(r => r.Vertical == candidate.Vertical && r.Code != NearDuplicateRule.RuleCode))
        {
            foreach (var proposed in rule.Check(candidate, context))
            {
                var draft = verticals.Get(candidate.Vertical).Review(candidate, rule.Code, proposed);
                if (draft is not null)
                {
                    findings.Add(new PreCheckFinding(rule.Code, draft.Kind, draft.Field, draft.CurrentValue, draft.Kind == FindingKind.Verify ? null : draft.SuggestedValue, draft.Params));
                }
            }
        }

        var duplicates = new List<PreCheckDuplicate>();
        if (context.DuplicateGroups.TryGetValue(candidate.Id, out var group))
        {
            var byId = others.ToDictionary(l => l.Id);
            duplicates.AddRange(group.ListingIds.Where(byId.ContainsKey).Select(id => new PreCheckDuplicate(id, byId[id].Ref, byId[id].Title)));
        }

        return new PreCheckResult(findings, duplicates);
    }
}
