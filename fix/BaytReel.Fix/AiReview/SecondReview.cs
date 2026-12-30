using System.Globalization;
using System.Text.Json;
using BaytReel.Core.Ai;
using BaytReel.Core.Checks;
using BaytReel.Core.Listings;
using BaytReel.Core.Products;
using BaytReel.Core.Verticals;

namespace BaytReel.Fix.AiReview;

/// <summary>The second reader's verdict on one proposed finding. It only judges: there is no field for a value.</summary>
/// <param name="Id">The finding's id in the request (<see cref="SecondReview.Key"/>).</param>
/// <param name="Decision">"agree", "disagree" or "unsure".</param>
/// <param name="Reason">One plain sentence.</param>
public sealed record FindingVerdict(string Id, string Decision, string Reason);

public sealed record SecondReviewAnswer(List<FindingVerdict> Verdicts);

/// <summary>The first-round model's second look at a finding the second reader was unsure about.</summary>
/// <param name="Decision">"keep", "change" or "drop".</param>
/// <param name="Quote">For "change": the exact words of the title or description that show the new value.</param>
public sealed record FindingRecheck(string Id, string Decision, string Quote, string? SuggestedValue, string Reason);

public sealed record RecheckAnswer(List<FindingRecheck> Rechecks);

/// <summary>What the second round decided for one finding; kept on the finding as evidence.</summary>
public sealed record SecondNote(string Verdict, string Reason, string? Recheck = null, string? RecheckReason = null);

/// <summary>A finding that survived the second round, with what the round said about it.</summary>
public sealed record ReviewedDraft(AiFindingDraft Draft, SecondNote? Note, AiFindingDraft? OriginalDraft = null);

public enum SecondVerdict
{
    Agree,
    Disagree,
    Unsure,

    /// <summary>The second reader gave no usable verdict (it failed, or skipped this finding).</summary>
    Unjudged,
}

/// <summary>How many findings each round kept and removed, for a run (and the audit).</summary>
public sealed class SecondRoundTally
{
    /// <summary>Findings the first round produced after its code checks.</summary>
    public int Candidates { get; set; }

    public int Agreed { get; set; }

    /// <summary>Removed by the second reader.</summary>
    public int Removed { get; set; }

    public int Unsure { get; set; }

    public int RecheckKept { get; set; }

    public int RecheckChanged { get; set; }

    /// <summary>Removed by the recheck, including an unsure finding whose recheck gave no usable answer.</summary>
    public int RecheckDropped { get; set; }

    /// <summary>Kept without a second opinion because the second reader gave no verdict.</summary>
    public int Unjudged { get; set; }
}

/// <summary>
/// The second round of the AI review. An independent reader, preferably another model than the first round, sees the
/// whole listing and selected higher-impact or uncertain findings, and answers agree, disagree or unsure with a short reason.
/// Disagree removes the finding. Unsure is left for manual review without a proposed edit. Agree keeps it.
/// Rechecks remain readable for batches already submitted under the former three-round process. The second reader never proposes a value, and nothing here makes a
/// finding more certain than the first round did: price, deal type, area, location and room-count findings stay
/// "likely" or "needs checking", never bulk-approvable.
/// </summary>
public static class SecondReview
{
    /// <summary>Spend a second opinion on conflicts, uncertain findings and important missing property facts.</summary>
    internal static bool NeedsJudgment(AiFindingDraft draft) =>
        draft.Severity == FindingSeverity.Serious || draft.Kind == FindingKind.Verify ||
        (draft.Code == ListingReviewRules.MissingDetail && draft.Field is
            "deal_type" or "category" or "location" or "price_amount" or "price_currency" or "price_period" or
            "attributes.property_type" or "attributes.bedrooms" or "attributes.bathrooms" or
            "attributes.size_sqm" or "attributes.land_sqm" or "attributes.payment_terms");

    public const string JudgeName = "fix.second_review";

    public const string RecheckName = "fix.recheck_finding";

    public const string PromptVersion = "v1";

    private const string JudgeInstructions = """
        You are the second reader of a real-estate listing review in Lebanon. A first reader proposed findings about one
        listing: a field that disagrees with the listing's own text, an empty field the text states, or a typo in the
        title. You see the whole listing: its fields (the "listing" data block), its free text (the "title" and
        "description" blocks) and the proposed findings (the "findings" data block). The text may be English, Arabic or
        French, and may mix them.
        Judge every finding on its own. Do not suggest values, new findings or edits; you only judge.
        - agree: the listing's own words prove the finding, and the suggested value is what they state.
        - disagree: the text does not prove it, the field is right as it is, or the first reader misread the listing.
          Typical misreadings: a rent whose price is yearly or monthly taken for a sale price (or the other way round);
          a price per m² or per month taken for the total; one unit's figures taken for a project that sells several
          units (ranges such as "1 to 4 bedrooms" or "from 120 sqm"); a size that measures a terrace, garden, basement
          or the total instead of the living area; a place spelled another way; a more specific type (a duplex is an
          apartment); a number that is not the one the field is about.
        - unsure: the text can be read both ways, or the evidence is thin. Say what would settle it.
        When you doubt, choose unsure, not agree. "id" is the finding's id from the "findings" block. Give every
        finding exactly one verdict, and "reason" is one plain sentence in English naming the words you relied on.
        """;

    private const string RecheckInstructions = """
        You reviewed a real-estate listing in Lebanon earlier and proposed findings. A second reader was unsure about
        some of them and gave a reason. You see the listing (the "listing", "title" and "description" data blocks), your
        findings and the second reader's reasons (the "findings" data block). Look again, using only what the listing's
        own text states. The text may be English, Arabic or French.
        For every finding, decide:
        - keep: the text proves it as proposed.
        - change: the text proves a different value for the same field. Give the new value in suggestedValue and the
          exact words from the title or description that show it in quote. Plain numbers (250, not "250 m²"); a deal
          type or a choice is one of the values the field allows.
        - drop: the text does not prove it, or you cannot tell. When you doubt, drop.
        Never change a price because of a period (per month, per year) or a per m² figure unless the text says plainly
        what the total is. "id" is the finding's id; "reason" is one plain sentence in English. For keep and drop,
        quote and suggestedValue are empty.
        """;

    public static AiTask<SecondReviewAnswer> Judge { get; } = new()
    {
        Name = JudgeName,
        PromptVersion = PromptVersion,
        Product = Product.Fix,
        Urgency = AiUrgency.Bulk,
        MaxTokens = 2000,
        Effort = AiEffort.Medium,
        Instructions = JudgeInstructions,
        OutputSchema = Schema(new Dictionary<string, object>
        {
            ["verdicts"] = ArrayOf(new Dictionary<string, object>
            {
                ["id"] = new { type = "string" },
                ["decision"] = new { type = "string", @enum = new[] { "agree", "disagree", "unsure" } },
                ["reason"] = new { type = "string" },
            }),
        }),
    };

    /// <summary>Runs on the first round's model: it takes <c>Ai:Tasks:fix.check_listing</c>'s settings.</summary>
    public static AiTask<RecheckAnswer> Recheck { get; } = new()
    {
        Name = RecheckName,
        SettingsName = ListingReviewTask.Name,
        PromptVersion = PromptVersion,
        Product = Product.Fix,
        Urgency = AiUrgency.Bulk,
        MaxTokens = 2000,
        Effort = AiEffort.Low,
        Instructions = RecheckInstructions,
        OutputSchema = Schema(new Dictionary<string, object>
        {
            ["rechecks"] = ArrayOf(new Dictionary<string, object>
            {
                ["id"] = new { type = "string" },
                ["decision"] = new { type = "string", @enum = new[] { "keep", "change", "drop" } },
                ["quote"] = new { type = "string" },
                ["suggestedValue"] = new { type = new[] { "string", "null" } },
                ["reason"] = new { type = "string" },
            }),
        }),
    };

    /// <summary>The listing for the second reader and the recheck: everything the first reader saw, and the photo count.</summary>
    public static AiRequest Request(Listing listing, VerticalDefinition vertical, IReadOnlyList<AiFindingDraft> drafts,
        IReadOnlyList<SecondNote?>? judgments = null, IReadOnlySet<string>? supported = null)
    {
        var task = judgments is null
            ? "Judge each proposed finding of this listing. Each finding has an id; answer with that id."
            : "Look again at the findings the second reader was unsure about. Each finding has an id; answer with that id.";
        var values = new Dictionary<string, object?>
        {
            ["ref"] = listing.Ref,
            ["deal_type"] = listing.DealType,
            ["category"] = listing.Category,
            ["price_amount"] = listing.PriceAmount,
            ["price_currency"] = listing.PriceCurrency,
            ["price_period"] = listing.PricePeriod?.ToString().ToLowerInvariant(),
            ["location"] = listing.Location,
            ["photo_count"] = listing.Photos.Count,
        };
        foreach (var attribute in vertical.Attributes.Where(a => supported is null || supported.Contains("attributes." + a.Name)
            || !MissingInformation.IsMissing(listing, "attributes." + a.Name)))
        {
            values["attributes." + attribute.Name] = listing.Attributes.TryGetValue(attribute.Name, out var value) ? value : null;
        }

        var findings = drafts.Select((d, i) => new Dictionary<string, object?>
        {
            ["id"] = Key(d),
            ["kind"] = d.Code switch { ListingReviewRules.MissingDetail => "missing_detail", ListingReviewRules.Typo => "typo", ListingReviewRules.RentPeriod => "rent_period", _ => "mismatch" },
            ["field"] = d.Field,
            ["current_value"] = d.CurrentValue,
            ["suggested_value"] = d.SuggestedValue,
            ["quote"] = d.Quote,
            ["second_reader_reason"] = judgments?[i]?.Reason,
        });
        return new AiRequest
        {
            Task = task,
            Related = new AiRelated("listing", listing.Id.ToString()),
            Data =
            [
                new AiData("listing", JsonSerializer.Serialize(values)),
                new AiData("title", listing.Title ?? ""),
                new AiData("description", listing.Description ?? ""),
                new AiData("findings", JsonSerializer.Serialize(findings)),
            ],
        };
    }

    /// <summary>
    /// Pairs each draft with the second reader's verdict. A draft the answer doesn't cover (no answer, an unknown id,
    /// a word that isn't a verdict) is <see cref="SecondVerdict.Unjudged"/>: it stays as the first round left it.
    /// </summary>
    public static List<(AiFindingDraft Draft, SecondVerdict Verdict, string Reason)> Apply(IReadOnlyList<AiFindingDraft> drafts, SecondReviewAnswer? answer)
    {
        var byId = new Dictionary<string, FindingVerdict>(StringComparer.Ordinal);
        foreach (var verdict in answer?.Verdicts ?? [])
        {
            byId.TryAdd(verdict.Id?.Trim() ?? "", verdict);
        }

        return drafts.Select(draft =>
        {
            var found = byId.GetValueOrDefault(Key(draft));
            var verdict = found?.Decision?.Trim().ToLowerInvariant() switch
            {
                "agree" => SecondVerdict.Agree,
                "disagree" => SecondVerdict.Disagree,
                "unsure" => SecondVerdict.Unsure,
                _ => SecondVerdict.Unjudged,
            };
            return (draft, verdict, Clean(found?.Reason));
        }).ToList();
    }

    /// <summary>
    /// What the recheck decided for <paramref name="original"/>: the draft to keep (the original or a changed
    /// one that passed the code checks again), or null to drop it. No usable recheck drops it: unsure and unchecked
    /// is not shown.
    /// </summary>
    public static (AiFindingDraft? Draft, string Decision, string Reason) Rechecked(Listing listing, VerticalDefinition vertical, AiFindingDraft original,
        RecheckAnswer? answer, IReadOnlySet<string> fieldsAlreadyReported, IReadOnlySet<string>? fieldsInUse)
    {
        var recheck = (answer?.Rechecks ?? []).FirstOrDefault(r => string.Equals(r.Id?.Trim(), Key(original), StringComparison.Ordinal));
        var reason = Clean(recheck?.Reason);
        switch (recheck?.Decision?.Trim().ToLowerInvariant())
        {
            case "keep":
                return (original, "keep", reason);
            case "change":
                var type = original.Code switch
                {
                    ListingReviewRules.Mismatch => "mismatch",
                    ListingReviewRules.MissingDetail => "missing_detail",
                    ListingReviewRules.Typo => "typo",
                    _ => null, // a rent-period question has no value to change
                };
                if (type is null || string.IsNullOrWhiteSpace(recheck.SuggestedValue))
                {
                    return (null, "drop", reason);
                }

                // The same checks as the first round: the quote is in the text, the value is one the vertical accepts.
                var issue = new ListingIssue(type, original.Field, recheck.Quote ?? "", recheck.SuggestedValue);
                var changed = ListingReviewRules.Check(listing, new ListingReviewAnswer([issue]), vertical, fieldsAlreadyReported, fieldsInUse)
                    .FirstOrDefault(d => d.Field == original.Field && d.Code == original.Code);
                return changed is null ? (null, "drop", reason) : (changed, "change", reason);
            default:
                return (null, "drop", reason);
        }
    }

    /// <summary>
    /// The id a finding has in the second round's requests: the start of its fingerprint, so an answer still matches its
    /// finding if the list around it changed while the batch ran.
    /// </summary>
    public static string Key(AiFindingDraft draft) => CollectAiReviewHandler.Fingerprint(draft)[..8];

    private static string Clean(string? reason)
    {
        var text = reason?.Trim() ?? "";
        return text.Length > 300 ? text[..300] : text;
    }

    private static Dictionary<string, object> ArrayOf(Dictionary<string, object> properties) => new()
    {
        ["type"] = "array",
        ["items"] = new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = properties.Keys.ToArray(),
            ["additionalProperties"] = false,
        },
    };

    private static Dictionary<string, JsonElement> Schema(Dictionary<string, object> properties) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = properties.Keys.ToArray(),
            ["additionalProperties"] = false,
        }))!;

    /// <summary>Counts for the run and log line.</summary>
    public static string Describe(SecondRoundTally t) => string.Create(CultureInfo.InvariantCulture,
        $"{t.Candidates} proposed, {t.Removed} removed by the second reader, {t.RecheckDropped} dropped and {t.RecheckChanged} changed by the recheck");
}
