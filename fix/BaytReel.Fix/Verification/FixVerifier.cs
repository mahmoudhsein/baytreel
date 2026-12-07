using System.Globalization;
using System.Text.Json;
using BaytReel.Core.Listings;
using BaytReel.Fix.Duplicates;
using BaytReel.Fix.Proposals;

namespace BaytReel.Fix.Verification;

/// <summary>
/// Decides whether an exported fix shows on the agency's site, from the listing as the last sync stored it
/// (architecture §5, step 6). Pure code, no AI: the approved value must be there (or, for a fix to part of a text,
/// the old words gone and the new ones in), a removal must have left the site, and a fix with no value counts once
/// the field holds something other than what was flagged.
/// </summary>
public static class FixVerifier
{
    /// <param name="partOfText">The finding fixes words inside the field (<c>part</c> parameter), not the whole value.</param>
    /// <param name="goneFromSite">A complete sync no longer found the listing on any of its sources.</param>
    public static LiveCheck Check(Proposal proposal, Listing? listing, bool partOfText, bool goneFromSite = false)
    {
        if (listing is null || proposal.Field is null)
        {
            return LiveCheck.CannotCheck;
        }

        if (proposal.Field == DuplicateEndpoints.StatusField)
        {
            return goneFromSite || listing.Status is ListingStatus.PossiblyRemoved or ListingStatus.Removed ? LiveCheck.Live : LiveCheck.NotLive;
        }

        if (!TryRead(listing, proposal.Field, out var current))
        {
            return LiveCheck.CannotCheck;
        }

        if (partOfText)
        {
            // A masked quote ("81••••60") can't be searched for in the text.
            if (string.IsNullOrEmpty(proposal.OldValue) || proposal.OldValue.Contains('•', StringComparison.Ordinal))
            {
                return LiveCheck.CannotCheck;
            }

            var text = Normalize(current) ?? "";
            var oldGone = !text.Contains(Normalize(proposal.OldValue)!, StringComparison.Ordinal);
            var newIn = string.IsNullOrWhiteSpace(proposal.NewValue) || text.Contains(Normalize(proposal.NewValue)!, StringComparison.Ordinal);
            return oldGone && newIn ? LiveCheck.Live : LiveCheck.NotLive;
        }

        if (proposal.NewValue is not null)
        {
            return Same(proposal.Field, current, proposal.NewValue) ? LiveCheck.Live : LiveCheck.NotLive;
        }

        // Approved without a value (a missing detail, a follow-up): live once the field holds something new.
        return Normalize(current) is not null && !Same(proposal.Field, current, proposal.OldValue) ? LiveCheck.Live : LiveCheck.NotLive;
    }

    /// <summary>The listing's value for a field as findings name it; false for fields a sync can't compare (photos).</summary>
    public static bool TryRead(Listing listing, string field, out string? value)
    {
        value = null;
        switch (field)
        {
            case "title": value = listing.Title; return true;
            case "description": value = listing.Description; return true;
            case "ref": value = listing.Ref; return true;
            case "deal_type": value = listing.DealType; return true;
            case "category": value = listing.Category; return true;
            case "location": value = listing.Location; return true;
            case "price_amount": value = listing.PriceAmount?.ToString(CultureInfo.InvariantCulture); return true;
        }

        if (!field.StartsWith("attributes.", StringComparison.Ordinal))
        {
            return false;
        }

        if (listing.Attributes.TryGetValue(field["attributes.".Length..], out var element))
        {
            value = element.ValueKind switch
            {
                JsonValueKind.String => element.GetString(),
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => element.GetRawText(),
            };
        }

        return true;
    }

    private static bool Same(string field, string? a, string? b)
    {
        var (x, y) = (Normalize(a), Normalize(b));
        if (x is null || y is null)
        {
            return x == y;
        }

        // Numbers compare as numbers: "250,000" and "250000", "3" and "3.0".
        if (decimal.TryParse(x.Replace(",", "", StringComparison.Ordinal), NumberStyles.Number, CultureInfo.InvariantCulture, out var m)
            && decimal.TryParse(y.Replace(",", "", StringComparison.Ordinal), NumberStyles.Number, CultureInfo.InvariantCulture, out var n))
        {
            return m == n;
        }

        // Choice fields (deal type, category) ignore case; text keeps it, since a fix may be only about capitals.
        return field is "deal_type" or "category"
            ? string.Equals(x, y, StringComparison.OrdinalIgnoreCase)
            : string.Equals(x, y, StringComparison.Ordinal);
    }

    /// <summary>Trimmed, runs of whitespace as one space; null when empty.</summary>
    private static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
