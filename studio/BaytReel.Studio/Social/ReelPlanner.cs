using System.Globalization;
using System.Text.Json;
using BaytReel.Core.Common;
using BaytReel.Studio.Drafts;

namespace BaytReel.Studio.Social;

/// <param name="TextEn">What the frame says in English; empty for a frame with no text.</param>
public sealed record ReelFrame(Guid PhotoId, string TextEn, string TextAr, int Seconds);

public sealed record ReelPlan(IReadOnlyList<ReelFrame> Frames, int TotalSeconds);

/// <summary>
/// Plans a reel from an approved listing's photos and confirmed facts (architecture §6.2): photo order, a short text
/// on each frame and its timing. It is plain code, not the model: every word comes from the listing's own facts or
/// fixed labels, so nothing can be invented. The browser makes the video from the plan.
/// </summary>
public static class ReelPlanner
{
    public const int MaxFrames = 6;

    public const int SecondsPerFrame = 4;

    /// <param name="photos">The draft's photos in their order.</param>
    /// <param name="coverPhotoId">The post's chosen cover; it opens the reel.</param>
    /// <param name="contact">A phone or WhatsApp number to end on; null when the profile has none.</param>
    public static ReelPlan Plan(Draft draft, IReadOnlyList<DraftPhoto> photos, Guid? coverPhotoId, string? contact)
    {
        var ordered = photos.OrderBy(p => p.Id == coverPhotoId ? 0 : 1).ThenBy(p => p.Position).ThenBy(p => p.Id).Take(MaxFrames).ToList();
        if (ordered.Count == 0)
        {
            return new ReelPlan([], 0);
        }

        var attributes = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(draft.AttributesJson, JsonDefaults.Options) ?? [];
        var rent = draft.DealType == "rent";

        // What can be said, most important first. The last frame is always the price and contact.
        var lines = new List<(string En, string Ar)>();
        var headline = (draft.Category, draft.Location) switch
        {
            ({ Length: > 0 } c, { Length: > 0 } l) => $"{c} · {l}",
            ({ Length: > 0 } c, _) => c,
            (_, { Length: > 0 } l) => l,
            _ => draft.Title ?? string.Empty,
        };
        if (headline.Length > 0)
        {
            lines.Add((headline, draft.TitleAr is { Length: > 0 } titleAr ? titleAr : headline));
        }

        if (Number(attributes, "size_sqm") is { } size)
        {
            lines.Add(($"{size} m²", $"{size} م²"));
        }

        if (Number(attributes, "bedrooms") is { } beds)
        {
            lines.Add(($"{beds} {(beds == "1" ? "bedroom" : "bedrooms")}", $"{beds} غرف نوم"));
        }

        if (Number(attributes, "bathrooms") is { } baths)
        {
            lines.Add(($"{baths} {(baths == "1" ? "bathroom" : "bathrooms")}", $"{baths} حمّامات"));
        }

        if (Number(attributes, "floor") is { } floor)
        {
            lines.Add(($"Floor {floor}", $"الطابق {floor}"));
        }

        var price = draft.PriceAmount is { } amount ? "$" + amount.ToString("N0", CultureInfo.InvariantCulture) : null;
        var last = (
            En: string.Join(" · ", new[] { price is null ? null : price + (rent ? " / month" : null), contact }.Where(s => !string.IsNullOrEmpty(s))),
            Ar: string.Join(" · ", new[] { price is null ? null : price + (rent ? " / شهريًا" : null), contact }.Where(s => !string.IsNullOrEmpty(s))));

        var frames = new List<ReelFrame>();
        for (var i = 0; i < ordered.Count; i++)
        {
            var isLast = i == ordered.Count - 1;
            var text = isLast ? last : i < lines.Count ? lines[i] : (En: string.Empty, Ar: string.Empty);
            frames.Add(new ReelFrame(ordered[i].Id, text.En, text.Ar, SecondsPerFrame));
        }

        return new ReelPlan(frames, frames.Sum(f => f.Seconds));
    }

    /// <summary>A whole number from the draft's attributes, as text; null when missing or not a number.</summary>
    private static string? Number(Dictionary<string, JsonElement> attributes, string name)
    {
        if (!attributes.TryGetValue(name, out var value))
        {
            return null;
        }

        var text = value.ValueKind == JsonValueKind.Number ? value.GetRawText() : value.GetString();
        return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) && number > 0
            ? number.ToString("0.##", CultureInfo.InvariantCulture)
            : null;
    }
}
