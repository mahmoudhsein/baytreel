using System.Text.Json;
using BaytReel.Core.Data;
using BaytReel.Core.Listings;
using BaytReel.Core.Verticals;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Checks;

/// <summary>Shared eligibility gate for missing-information findings, before and after AI review.</summary>
public static class MissingInformation
{
    public const string AiCheckCode = "ai_missing_detail";

    public static bool HasValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => false,
        JsonValueKind.String => !string.IsNullOrWhiteSpace(value.GetString()),
        _ => true, // Zero and false are values, not missing.
    };

    public static bool IsMissing(Listing listing, string field) => field switch
    {
        "title" => string.IsNullOrWhiteSpace(listing.Title),
        "description" => string.IsNullOrWhiteSpace(listing.Description),
        "ref" => string.IsNullOrWhiteSpace(listing.Ref),
        "deal_type" => string.IsNullOrWhiteSpace(listing.DealType),
        "category" => string.IsNullOrWhiteSpace(listing.Category),
        "price_amount" => listing.PriceAmount is null,
        "location" => string.IsNullOrWhiteSpace(listing.Location),
        "photos" => listing.Photos.Count == 0,
        _ when field.StartsWith("attributes.", StringComparison.Ordinal) =>
            !listing.Attributes.TryGetValue(field["attributes.".Length..], out var value) || !HasValue(value),
        _ => false,
    };

    public static bool CanReport(Listing listing, string field, VerticalDefinition vertical, IReadOnlySet<string>? supported)
    {
        if ((supported is not null && !supported.Contains(field)) || !IsMissing(listing, field))
        {
            return false;
        }

        // Category and the normalized kind are two representations of the same listing field.
        if (vertical.KindAttribute is { } kind)
        {
            if (field == "attributes." + kind && !IsMissing(listing, "category")
                || field == "category" && !IsMissing(listing, "attributes." + kind))
            {
                return false;
            }
        }

        return vertical.IsApplicableMissingField(listing, field);
    }

    /// <summary>Close invalid open AI missing-detail findings, including unsupported suggested values; preserve reviewer decisions and other AI findings.</summary>
    public static async Task<int> ResolveStaleAsync(CoreDbContext db, IReadOnlyList<Listing> listings,
        IReadOnlyDictionary<Guid, IReadOnlySet<string>> catalog, VerticalRegistry verticals, DateTimeOffset now,
        CancellationToken cancellationToken, IReadOnlySet<(Guid ListingId, string Field, string Value)>? superseded = null)
    {
        var byId = listings.ToDictionary(l => l.Id);
        var open = await db.Set<Finding>()
            .Where(f => f.Source == FindingSource.Ai && f.Status == FindingStatus.Open && f.CheckCode == AiCheckCode)
            .ToListAsync(cancellationToken);
        var resolved = 0;
        foreach (var finding in open)
        {
            if (finding.Field is { } field && byId.TryGetValue(finding.ListingId, out var listing)
                && catalog.TryGetValue(listing.Id, out var supported) && verticals.Exists(listing.Vertical)
                && (!CanReport(listing, field, verticals.Get(listing.Vertical), supported)
                    || (finding.SuggestedValue is { } value && (superseded?.Contains((listing.Id, field, value)) == true
                        || verticals.Get(listing.Vertical).Review(listing, AiCheckCode,
                        new FindingDraft(finding.Kind, finding.Severity)
                        {
                            Field = field,
                            CurrentValue = finding.CurrentValue,
                            SuggestedValue = finding.SuggestedValue,
                            Params = finding.Params,
                            Evidence = finding.Evidence,
                        }) is null))))
            {
                finding.Status = FindingStatus.Resolved;
                finding.ClosedAt = now;
                resolved++;
            }
        }

        return resolved; // Caller saves alongside its other changes.
    }
}
