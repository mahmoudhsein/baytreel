using System.Collections.Concurrent;
using System.Text.Json;
using BaytReel.Core.Ai;
using BaytReel.Core.Products;
using BaytReel.Core.Verticals;

namespace BaytReel.Fix.AiReview;

/// <summary>What the AI says is wrong with one listing; checked by <see cref="ListingReviewRules"/> before it becomes a finding.</summary>
public sealed record ListingReviewAnswer(List<ListingIssue> Issues);

/// <param name="Type">"mismatch" (a field disagrees with the text), "missing_detail" (the text states what an empty field lacks), "typo" (title).</param>
/// <param name="Quote">The exact words of the title or description that show it.</param>
public sealed record ListingIssue(string Type, string Field, string Quote, string? SuggestedValue);

/// <summary>The AI review task (<c>fix.check_listing</c>, architecture §4.8 check 2), one schema per vertical.</summary>
public static class ListingReviewTask
{
    public const string Name = "fix.check_listing";

    public const string PromptVersion = "v3";

    /// <summary>The fields a review may talk about besides the vertical's attributes (as findings name them).</summary>
    public static readonly string[] CoreFields = ["title", "deal_type", "category", "price_amount", "location"];

    private static readonly ConcurrentDictionary<string, AiTask<ListingReviewAnswer>> ByVertical = new();

    private const string Instructions = """
        You review one listing from an agency's catalog: its fields (the "listing" data block) and its free text (the
        "title" and "description" blocks). Report only problems the text proves:
        - mismatch: a field says one thing and the title or description clearly says another (the description says
          3 bedrooms, the field says 2; the title says "for rent", the deal type is sale; the text describes a villa,
          the category is apartment). Give the value the text states as suggestedValue.
        - missing_detail: a field is empty and the text states its value plainly ("on the 5th floor", "250 m²"). Give
          that value as suggestedValue.
        - typo: a clear spelling mistake in the title. Give the whole title, corrected and otherwise unchanged, as
          suggestedValue. Don't restyle or rewrite titles.
        For every issue, "quote" is the exact words copied from the title or description that show it (a few words,
        not the whole text). "field" is one of the field names in the "fields" block. Numbers in suggestedValue are
        plain (250, not "250 m²"); a deal type or a choice is one of the values listed for it.
        For bedrooms, read the entire description and title, not just the first number. A master bedroom is a
        bedroom. "3 bedrooms + 1 master bedroom" is 4; "3 bedrooms including 1 master" is 3. If the text lists
        the master separately but does not say whether it is included, do not report a bedroom discrepancy.
        A master-bedroom subtotal alone does not establish the total.
        Ignore size or price differences under 2% (rounding). When the text also mentions a terrace, garden, basement,
        roof or a total area, don't report the size at all: the field may measure something else. Don't report a
        spelling of a place or word the site itself uses in more than one way.
        Don't report anything already listed in the "already_reported" block, problems you only suspect, prices that
        merely look high or low, or anything about agents, owners or contact details. When nothing is wrong, return no
        issues. Most listings have none or one or two.
        """;

    public static AiTask<ListingReviewAnswer> For(VerticalDefinition vertical) => ByVertical.GetOrAdd(vertical.Id, _ => new AiTask<ListingReviewAnswer>
    {
        Name = Name,
        PromptVersion = PromptVersion,
        Product = Product.Fix,
        Urgency = AiUrgency.Bulk,
        MaxTokens = 1500,
        Effort = AiEffort.Low,
        Instructions = Instructions,
        OutputSchema = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = new Dictionary<string, object>
            {
                ["issues"] = new Dictionary<string, object>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object>
                    {
                        ["type"] = "object",
                        ["properties"] = new Dictionary<string, object>
                        {
                            ["type"] = new { type = "string", @enum = new[] { "mismatch", "missing_detail", "typo" } },
                            ["field"] = new { type = "string", @enum = Fields(vertical) },
                            ["quote"] = new { type = "string" },
                            ["suggestedValue"] = new { type = new[] { "string", "null" } },
                        },
                        ["required"] = new[] { "type", "field", "quote", "suggestedValue" },
                        ["additionalProperties"] = false,
                    },
                },
            },
            ["required"] = new[] { "issues" },
            ["additionalProperties"] = false,
        }))!,
    });

    /// <summary>Core fields, then "attributes.{name}" for each of the vertical's attributes.</summary>
    public static string[] Fields(VerticalDefinition vertical) =>
        [.. CoreFields, .. vertical.Attributes.Select(a => "attributes." + a.Name)];
}
