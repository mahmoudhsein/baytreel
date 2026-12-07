using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Verticals;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Listings;

/// <summary>A listing's content as a source provides it, already mapped to the vertical's fields.</summary>
public sealed record ListingContent
{
    public string? Ref { get; init; }

    public string? DealType { get; init; }

    public string? Category { get; init; }

    public string? Title { get; init; }

    public string? Description { get; init; }

    public long? PriceAmount { get; init; }

    public string? PriceCurrency { get; init; }

    public PricePeriod? PricePeriod { get; init; }

    public string? Location { get; init; }

    public Dictionary<string, JsonElement> Attributes { get; init; } = [];

    public List<string> PhotoUrls { get; init; } = [];

    /// <summary>
    /// Each photo's text on the source (alt text), by position in <see cref="PhotoUrls"/>; null when the source gives none.
    /// Left out of the content hash when null, so sources without captions keep their hashes.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<string?>? PhotoCaptions { get; init; }
}

/// <summary>One item read from a source.</summary>
public sealed record SourceItem(string ExternalId, string? SourceUrl, string? RawHash, ListingContent Content);

public enum UpsertOutcome
{
    Created,
    Updated,
    Unchanged,
}

/// <param name="Problems">Values the vertical rejected; shown on the source's page.</param>
public sealed record UpsertResult(Guid ListingId, UpsertOutcome Outcome, IReadOnlyList<AttributeProblem> Problems);

/// <summary>
/// Writes listings for the current tenant. Every content or status change writes a
/// <see cref="ListingVersion"/> with the before and after snapshots, so "who changed this price, and
/// why?" always has an answer.
/// </summary>
public sealed partial class ListingStore(CoreDbContext db, ITenantContext tenant, VerticalRegistry verticals, TimeProvider time)
{
    public const int TitleMaxLength = 500;
    public const int CaptionMaxLength = 300;
    private const int DescriptionMaxLength = 20_000;

    /// <summary>
    /// Records that <paramref name="source"/> returned <paramref name="item"/>: creates the listing,
    /// updates it if its content changed, or only marks it seen. A new source row is linked to an
    /// existing listing with the same REF when exactly one exists.
    /// </summary>
    public async Task<UpsertResult> UpsertFromSourceAsync(ListingSource source, SourceItem item, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var vertical = verticals.Get(source.Vertical);
        var (content, problems) = Clean(vertical, item.Content);
        var hash = Hash(content);

        var link = await db.Set<SourceListing>()
            .SingleOrDefaultAsync(s => s.SourceId == source.Id && s.ExternalId == item.ExternalId, cancellationToken);
        Listing? listing = null;
        if (link is not null)
        {
            listing = await db.Set<Listing>().Include(l => l.Photos).SingleAsync(l => l.Id == link.ListingId, cancellationToken);
        }
        else if (content.Ref is { } reference)
        {
            var linked = db.Set<SourceListing>().Where(s => s.SourceId == source.Id).Select(s => s.ListingId);
            var matches = await db.Set<Listing>().Include(l => l.Photos)
                .Where(l => l.Ref == reference && l.Vertical == vertical.Id && !linked.Contains(l.Id))
                .Take(2)
                .ToListAsync(cancellationToken);
            listing = matches.Count == 1 ? matches[0] : null;
        }

        UpsertOutcome outcome;
        if (listing is null)
        {
            listing = new Listing
            {
                AgencyId = tenant.AgencyId ?? throw new InvalidOperationException("Writing listings needs a tenant."),
                Id = Guid.CreateVersion7(now),
                Vertical = vertical.Id,
                ContentHash = hash,
                FirstSeenAt = now,
                LastSeenAt = now,
                UpdatedAt = now,
            };
            Apply(listing, content);
            db.Add(listing);
            AddVersion(listing, before: null, ListingActor.Sync, source.Id, ["created"], now);
            outcome = UpsertOutcome.Created;
        }
        else
        {
            var before = Snapshot(listing);
            var statusChanged = listing.Status is ListingStatus.PossiblyRemoved or ListingStatus.Removed;
            if (listing.ContentHash != hash || statusChanged)
            {
                var previous = ContentOf(listing);
                Apply(listing, content);
                if (statusChanged)
                {
                    listing.Status = ListingStatus.Active;
                }

                listing.ContentHash = hash;
                listing.UpdatedAt = now;
                var changed = ChangedFields(previous, content);
                if (statusChanged)
                {
                    changed.Add("status");
                }

                AddVersion(listing, before, ListingActor.Sync, source.Id, changed, now);
                outcome = UpsertOutcome.Updated;
            }
            else
            {
                outcome = UpsertOutcome.Unchanged;
            }

            listing.LastSeenAt = now;
        }

        if (link is null)
        {
            db.Add(new SourceListing
            {
                Id = Guid.CreateVersion7(now),
                SourceId = source.Id,
                ExternalId = item.ExternalId,
                ListingId = listing.Id,
                FirstSeenAt = now,
                LastSeenAt = now,
                SourceUrl = item.SourceUrl,
                RawHash = item.RawHash,
            });
        }
        else
        {
            link.LastSeenAt = now;
            link.MissingSince = null;
            link.MissedCompleteRuns = 0;
            link.SourceUrl = item.SourceUrl;
            link.RawHash = item.RawHash;
        }

        await db.SaveChangesAsync(cancellationToken);
        return new UpsertResult(listing.Id, outcome, problems);
    }

    /// <summary>
    /// Marks listings that complete syncs no longer find (architecture §4.5, removal): possibly removed
    /// after <paramref name="possiblyRemovedAfter"/> runs, removed after <paramref name="removedAfter"/>,
    /// counting only runs that missed it in every source. Writes a version for each change.
    /// </summary>
    /// <returns>How many listings became possibly removed and removed.</returns>
    public async Task<(int PossiblyRemoved, int Removed)> MarkMissingAsync(
        ListingSource source,
        DateTimeOffset seenSince,
        int possiblyRemovedAfter,
        int removedAfter,
        CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var missing = await db.Set<SourceListing>()
            .Where(s => s.SourceId == source.Id && s.LastSeenAt < seenSince)
            .ToListAsync(cancellationToken);
        foreach (var row in missing)
        {
            row.MissedCompleteRuns++;
            row.MissingSince ??= now;
        }

        await db.SaveChangesAsync(cancellationToken);

        var listingIds = missing.Select(m => m.ListingId).Distinct().ToList();
        var leastMissed = await db.Set<SourceListing>()
            .Where(s => listingIds.Contains(s.ListingId))
            .GroupBy(s => s.ListingId)
            .Select(g => new { ListingId = g.Key, Missed = g.Min(s => s.MissedCompleteRuns) })
            .ToDictionaryAsync(x => x.ListingId, x => x.Missed, cancellationToken);

        var possiblyRemoved = 0;
        var removed = 0;
        foreach (var chunk in listingIds.Chunk(500))
        {
            var listings = await db.Set<Listing>().Include(l => l.Photos)
                .Where(l => chunk.Contains(l.Id) && (l.Status == ListingStatus.Active || l.Status == ListingStatus.PossiblyRemoved))
                .ToListAsync(cancellationToken);
            foreach (var listing in listings)
            {
                var missed = leastMissed.GetValueOrDefault(listing.Id);
                var next = missed >= removedAfter ? ListingStatus.Removed
                    : missed >= possiblyRemovedAfter ? ListingStatus.PossiblyRemoved
                    : listing.Status;
                if (next == listing.Status)
                {
                    continue;
                }

                var before = Snapshot(listing);
                listing.Status = next;
                listing.UpdatedAt = now;
                AddVersion(listing, before, ListingActor.Sync, source.Id, ["status"], now);
                if (next == ListingStatus.Removed)
                {
                    removed++;
                }
                else
                {
                    possiblyRemoved++;
                }
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        return (possiblyRemoved, removed);
    }

    /// <summary>Normalizes the content and drops what the vertical rejects.</summary>
    internal static (ListingContent Content, List<AttributeProblem> Problems) Clean(VerticalDefinition vertical, ListingContent input)
    {
        var (attributes, problems) = vertical.Validate(input.Attributes);

        var dealType = Text(input.DealType)?.ToLowerInvariant();
        if (dealType is not null && !vertical.DealTypes.Contains(dealType))
        {
            problems.Add(new AttributeProblem("deal_type", "invalid_value", dealType));
            dealType = null;
        }

        var currency = Text(input.PriceCurrency)?.ToUpperInvariant();
        if (currency is not null && (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper)))
        {
            problems.Add(new AttributeProblem("price_currency", "invalid_value", currency));
            currency = null;
        }

        var price = input.PriceAmount;
        if (price < 0)
        {
            problems.Add(new AttributeProblem("price_amount", "invalid_value", price.ToString()));
            price = null;
        }

        // Photos with their captions, kept together: blank URLs dropped, each URL once, at most 100.
        var photos = input.PhotoUrls
            .Select((url, i) => (Url: url?.Trim() ?? "", Caption: Limit(Text(input.PhotoCaptions?.ElementAtOrDefault(i)), CaptionMaxLength, "photo_caption", problems)))
            .Where(p => p.Url.Length > 0)
            .DistinctBy(p => p.Url)
            .Take(100)
            .ToList();

        return (new ListingContent
        {
            Ref = NormalizeRef(input.Ref),
            DealType = dealType,
            Category = Limit(Text(input.Category), 80, "category", problems),
            Title = Limit(Text(input.Title), TitleMaxLength, "title", problems),
            Description = Limit(input.Description?.Trim() is { Length: > 0 } d ? d : null, DescriptionMaxLength, "description", problems),
            PriceAmount = price,
            PriceCurrency = price is null ? null : currency,
            PricePeriod = price is null ? null : input.PricePeriod,
            Location = Limit(Text(input.Location), 200, "location", problems),
            Attributes = attributes,
            PhotoUrls = photos.Select(p => p.Url).ToList(),
            PhotoCaptions = photos.Any(p => p.Caption is not null) ? photos.Select(p => p.Caption).ToList() : null,
        }, problems);
    }

    /// <summary>
    /// The REF as the agency writes it, without the label or marks sites put around it: "#cd143282 " → "CD143282",
    /// "Ref: CD-1" → "CD-1", "REF#CD143282" → "CD143282", "Reference No. 512" → "512", "المرجع: 77" → "77",
    /// "CD 143144" → "CD143144".
    /// </summary>
    public static string? NormalizeRef(string? value)
    {
        if (Text(value) is not { } text)
        {
            return null;
        }

        text = RefLabel().Replace(text, "").Trim().TrimStart('#').Trim().ToUpperInvariant();
        if (LettersSpaceDigits().Match(text) is { Success: true } split)
        {
            text = split.Groups[1].Value + split.Groups[2].Value;
        }

        return text is { Length: > 0 and <= 40 } ? text : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(
        @"^\s*(?:ref(?:erence)?\.?(?:\s*(?:no|number|code|id))?|property\s*(?:id|code|no)|listing\s*(?:id|code|no)|code|id|no|رقم\s*المرجع|الرمز\s*المرجعي|المرجع|الرمز)\s*\.?\s*(?:[:#]\s*|\s+(?=\S))",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase, 1000)]
    private static partial System.Text.RegularExpressions.Regex RefLabel();

    [System.Text.RegularExpressions.GeneratedRegex(@"^([A-Z]{1,5})\s+(\d+)$", System.Text.RegularExpressions.RegexOptions.None, 1000)]
    private static partial System.Text.RegularExpressions.Regex LettersSpaceDigits();

    private static string? Text(string? value)
    {
        var trimmed = value is null ? null : string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static string? Limit(string? value, int maxLength, string field, List<AttributeProblem> problems)
    {
        if (value is null || value.Length <= maxLength)
        {
            return value;
        }

        problems.Add(new AttributeProblem(field, "too_long", value[..40]));
        return value[..maxLength];
    }

    private static void Apply(Listing listing, ListingContent content)
    {
        listing.Ref = content.Ref;
        listing.DealType = content.DealType;
        listing.Category = content.Category;
        listing.Title = content.Title;
        listing.Description = content.Description;
        listing.PriceAmount = content.PriceAmount;
        listing.PriceCurrency = content.PriceCurrency;
        listing.PricePeriod = content.PricePeriod;
        listing.Location = content.Location;
        listing.Attributes = content.Attributes;

        var urls = listing.Photos.OrderBy(p => p.Position).Select(p => p.SourceUrl).ToList();
        if (!urls.SequenceEqual(content.PhotoUrls))
        {
            listing.Photos.Clear();
            listing.Photos.AddRange(content.PhotoUrls.Select((url, i) => new ListingPhoto
            {
                Id = Guid.CreateVersion7(),
                AgencyId = listing.AgencyId,
                ListingId = listing.Id,
                Position = i,
                SourceUrl = url,
                Caption = content.PhotoCaptions?.ElementAtOrDefault(i),
            }));
        }
        else
        {
            foreach (var photo in listing.Photos)
            {
                photo.Caption = content.PhotoCaptions?.ElementAtOrDefault(photo.Position);
            }
        }
    }

    internal static ListingContent ContentOf(Listing listing) => new()
    {
        Ref = listing.Ref,
        DealType = listing.DealType,
        Category = listing.Category,
        Title = listing.Title,
        Description = listing.Description,
        PriceAmount = listing.PriceAmount,
        PriceCurrency = listing.PriceCurrency,
        PricePeriod = listing.PricePeriod,
        Location = listing.Location,
        Attributes = listing.Attributes,
        PhotoUrls = listing.Photos.OrderBy(p => p.Position).Select(p => p.SourceUrl).ToList(),
        PhotoCaptions = listing.Photos.Any(p => p.Caption is not null)
            ? listing.Photos.OrderBy(p => p.Position).Select(p => p.Caption).ToList()
            : null,
    };

    private static JsonDocument Snapshot(Listing listing) =>
        JsonSerializer.SerializeToDocument(new { listing.Status, Content = ContentOf(listing) }, JsonDefaults.Options);

    /// <summary>Stable across runs: attributes sorted by name.</summary>
    internal static string Hash(ListingContent content)
    {
        var canonical = content with { Attributes = new Dictionary<string, JsonElement>(content.Attributes.OrderBy(a => a.Key, StringComparer.Ordinal)) };
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical, JsonDefaults.Options)));
        return Convert.ToHexStringLower(bytes);
    }

    internal static List<string> ChangedFields(ListingContent before, ListingContent after)
    {
        var changed = new List<string>();
        void Check<T>(string name, T a, T b)
        {
            if (!EqualityComparer<T>.Default.Equals(a, b))
            {
                changed.Add(name);
            }
        }

        Check("ref", before.Ref, after.Ref);
        Check("deal_type", before.DealType, after.DealType);
        Check("category", before.Category, after.Category);
        Check("title", before.Title, after.Title);
        Check("description", before.Description, after.Description);
        Check("price_amount", before.PriceAmount, after.PriceAmount);
        Check("price_currency", before.PriceCurrency, after.PriceCurrency);
        Check("price_period", before.PricePeriod, after.PricePeriod);
        Check("location", before.Location, after.Location);
        foreach (var key in before.Attributes.Keys.Union(after.Attributes.Keys).Order(StringComparer.Ordinal))
        {
            var a = before.Attributes.TryGetValue(key, out var x) ? x.GetRawText() : null;
            var b = after.Attributes.TryGetValue(key, out var y) ? y.GetRawText() : null;
            Check("attributes." + key, a, b);
        }

        if (!before.PhotoUrls.SequenceEqual(after.PhotoUrls))
        {
            changed.Add("photos");
        }
        else if (!(before.PhotoCaptions ?? []).SequenceEqual(after.PhotoCaptions ?? []))
        {
            changed.Add("photo_captions");
        }

        return changed;
    }

    private void AddVersion(Listing listing, JsonDocument? before, ListingActor actor, Guid? sourceId, List<string> changed, DateTimeOffset now) =>
        db.Add(new ListingVersion
        {
            Id = Guid.CreateVersion7(now),
            ListingId = listing.Id,
            ChangedAt = now,
            ActorType = actor,
            SourceId = sourceId,
            Before = before,
            After = Snapshot(listing),
            ChangedFields = changed,
        });
}
