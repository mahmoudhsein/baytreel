using System.Text.Json;
using System.Text.RegularExpressions;
using BaytReel.Core.Checks;
using BaytReel.Core.Listings;

namespace BaytReel.Core.Verticals.RealEstate;

/// <summary>
/// The shared evidence step for real estate (see <see cref="VerticalDefinition.Review"/>): before a check's proposal
/// about a price or a deal type is shown, the listing's own words are read (title, and the heading and figures of the
/// description, English and Arabic). Text that explains the current value ends the finding; text that backs the
/// current value while a number looks odd, or no text at all, leaves only "needs checking" with the reason, never a
/// suggested value. Checks that already read the text to make their finding (the text-vs-field cross checks,
/// typos, formats, vague location, duplicates) stand as they are.
/// </summary>
internal static partial class RealEstateEvidence
{
    private static readonly HashSet<string> PriceChecks = ["deal_type_price", "price_per_sqm", "price_outlier", "instalment_price"];

    /// <summary>Fields whose change misleads a buyer if wrong: a rule alone never makes them a sure fix.</summary>
    private static readonly HashSet<string> Sensitive =
    [
        "price_amount", "deal_type", "location", "attributes.size_sqm", "attributes.land_sqm", "attributes.bedrooms", "attributes.bathrooms",
    ];

    /// <summary>Text-vs-field checks compare one number with one number; a project's text gives ranges ("1 to 4 bedrooms", "from 120 sqm").</summary>
    private static readonly HashSet<string> OneUnitChecks = ["counts_vs_text", "area_vs_text", "price_vs_text", "detail_in_text"];

    public static FindingDraft? Review(Listing l, string ruleCode, FindingDraft draft)
    {
        // Keep the other one-unit cross-checks unchanged. A building with "2 apartments per floor" may still
        // advertise a single unit, with its own furnishing and parking.
        var isOneUnitDetail = ruleCode == "detail_in_text" && (draft.Field is "attributes.furnished" or "attributes.parking_spaces");
        if (isOneUnitDetail ? Rules.MissingFieldsRule.IsMultiUnitOffering(l)
            : OneUnitChecks.Contains(ruleCode) && Rules.Re.IsProject(l))
        {
            return null;
        }

        if (ruleCode == "ai_mismatch")
        {
            if (draft.Field == "attributes.payment_terms")
            {
                return ReviewRentalPayment(l, draft);
            }

            if ((draft.Field is "category" or "attributes.property_type") && draft.SuggestedValue is { } proposed)
            {
                var current = draft.Field == "category" ? l.Category : Rules.Re.Text(l, "property_type");
                if (current is not null && new RealEstateVertical().ConsistentWithText(current, proposed, $"{l.Title}\n{l.Description}"))
                {
                    return null;
                }
            }
        }

        if (ruleCode == MissingInformation.AiCheckCode && !SupportsMissingSuggestion(l, draft))
        {
            return null;
        }

        return Read(l, ruleCode, draft) is { } reviewed
            ? (reviewed.Kind == FindingKind.Confirmed && reviewed.Field is not null && Sensitive.Contains(reviewed.Field)
                ? reviewed with { Kind = FindingKind.Likely } : reviewed)
            : null;
    }

    /// <summary>
    /// Lebanese rental listings use Cash / Installments Available for the payment classification. The number
    /// of months paid in advance and the broker's commission are terms of the rental, not alternative methods.
    /// </summary>
    private static FindingDraft? ReviewRentalPayment(Listing listing, FindingDraft draft)
    {
        if (!string.Equals(listing.DealType, "rent", StringComparison.OrdinalIgnoreCase)
            || !listing.Attributes.TryGetValue("payment_terms", out var attribute) || attribute.ValueKind != JsonValueKind.String
            || attribute.GetString()?.Trim() is not { } current
            || !draft.Params.TryGetValue("quote", out var quote))
        {
            return draft;
        }

        var isCash = current.Equals("Cash", StringComparison.OrdinalIgnoreCase)
            || current.Equals("Cash only", StringComparison.OrdinalIgnoreCase);
        var isInstallments = InstallmentValue().IsMatch(current);
        if (!isCash && !isInstallments)
        {
            return draft;
        }

        // A quoted advance schedule or fee must still occur in the listing (including on a subsequent sync).
        var fullText = $"{listing.Title}\n{listing.Description}";
        if (!PaymentWhitespace().Replace(fullText, " ").Contains(PaymentWhitespace().Replace(quote.Trim(), " "), StringComparison.OrdinalIgnoreCase))
        {
            return draft;
        }

        var advance = AdvanceRent().IsMatch(quote);
        if ((!advance && !RentalFee().IsMatch(quote)) || AlternativePayment().IsMatch(quote))
        {
            return draft;
        }

        // Fee-only text never proves that installments are wrong. Where the listing explicitly mentions a
        // different payment option, do not infer Cash from an isolated schedule.
        if (isCash || !advance || AlternativePayment().IsMatch(fullText))
        {
            return null;
        }

        return draft with { CurrentValue = current, SuggestedValue = "Cash", Kind = FindingKind.Likely };
    }

    [GeneratedRegex(@"^(?:instal{1,2}ments?(?:\s+available)?)$", RegexOptions.IgnoreCase)]
    private static partial Regex InstallmentValue();

    [GeneratedRegex(@"\b(?:\d+|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)\s*[- ]?\s*months?\s+(?:(?:rent|payment|paid)\s+)?(?:in\s+advance|advance|up[\s-]?front)\b|\b\d+\s+mois\s+d['’]avance\b|\d+\s*(?:أشهر|اشهر|شهور|شهر)\s*(?:مقدم[ااً]?|سلف[ااً]?)", RegexOptions.IgnoreCase)]
    private static partial Regex AdvanceRent();

    [GeneratedRegex(@"\b(?:commission|broker(?:age)?\s+fee|security\s+deposit)\b|عمولة|تأمين", RegexOptions.IgnoreCase)]
    private static partial Regex RentalFee();

    [GeneratedRegex(@"\b(?:instal{1,2}ments?|payment\s+plans?|financ(?:ing|ed)|mortgage|bank\s+transfer|cheques?|checks?|credit\s+card|debit\s+card|wire\s+transfer)\b|تقسيط|أقساط|اقساط|تحويل\s+بنكي|شيك", RegexOptions.IgnoreCase)]
    private static partial Regex AlternativePayment();

    [GeneratedRegex(@"\s+")]
    private static partial Regex PaymentWhitespace();

    /// <summary>Read the same evidence as the existing deterministic completeness checks before accepting an AI value.</summary>
    private static bool SupportsMissingSuggestion(Listing listing, FindingDraft draft)
    {
        var text = Rules.Cross.Text(listing);
        return draft.Field switch
        {
            "attributes.floor" => draft.SuggestedValue is { } floor && Rules.MissingFieldsRule.FloorForListing(listing) == floor,
            "attributes.furnished" => draft.SuggestedValue is { } furnishing
                && Rules.DetailsOnlyInTextRule.Furnishing(text) is { } statedFurnishing && statedFurnishing.Value == furnishing,
            "attributes.parking_spaces" => draft.SuggestedValue is { } parking
                && Rules.DetailsOnlyInTextRule.ParkingIn(text) is { } statedParking && statedParking.Value == parking,
            // A new building may contain a used unit. Demand independent evidence of the unit when both are mentioned.
            "attributes.condition" when draft.SuggestedValue == "new" =>
                !NewBuilding().IsMatch(text) || NewUnit().IsMatch(text),
            _ => true,
        };
    }

    [GeneratedRegex(@"\b(?:brand[\s-]+new|newly\s+(?:built|constructed)|new)\s+(?:(?:commercial|residential|modern)\s+)?(?:building|center|centre|tower)\b|مبنى\s+جديد", RegexOptions.IgnoreCase)]
    private static partial Regex NewBuilding();

    [GeneratedRegex(@"\b(?:brand[\s-]+new|newly\s+(?:built|constructed)|new)\s+(?:(?:\d+\s*(?:sqm|m²|m2)|commercial|residential|fully\s+decorated|garden|duplex)\s+)*(?:apartment|flat|unit|office|villa|duplex|triplex|penthouse|warehouse|shop|property|residence)\b|\b(?:apartment|flat|unit|office|villa|duplex|property)\s+(?:is\s+)?(?:brand[\s-]+new|never[\s-]+(?:occupied|inhabited))\b|شقة\s+جديدة", RegexOptions.IgnoreCase)]
    private static partial Regex NewUnit();

    private static FindingDraft? Read(Listing l, string ruleCode, FindingDraft draft)
    {
        if (!PriceChecks.Contains(ruleCode))
        {
            return draft;
        }

        // "$90,000 / year" explains a stored $7,500: neither a price per m² nor a sale price nor an outlier.
        if (PriceMeaning.StatesThePrice(l))
        {
            return null;
        }

        var textDeal = PriceMeaning.Deal(l.Title, l.Description);
        if (draft.Kind == FindingKind.Verify && ruleCode != "price_per_sqm")
        {
            return draft;
        }

        switch (ruleCode)
        {
            case "price_per_sqm" when textDeal == "rent":
                return null;

            case "deal_type_price":
                if (draft.Kind == FindingKind.Confirmed && textDeal is not null && textDeal == draft.SuggestedValue)
                {
                    return draft;
                }

                return NeedsChecking(draft, textDeal is not null && textDeal == l.DealType ? "text_supports_current" : "no_text_evidence", textDeal ?? l.DealType);

            case "price_outlier":
                return NeedsChecking(draft, "numbers_only", null);

            default:
                return draft;
        }
    }

    private static FindingDraft NeedsChecking(FindingDraft draft, string reason, string? deal)
    {
        var parameters = new Dictionary<string, string>(draft.Params) { ["reason"] = reason };
        if (deal is not null)
        {
            parameters["deal"] = deal;
        }

        return draft with { Kind = FindingKind.Verify, SuggestedValue = null, Params = parameters };
    }
}
