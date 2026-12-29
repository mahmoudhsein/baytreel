using System.Text.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Listings;
using BaytReel.Studio.Data;
using BaytReel.Studio.Drafts;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Studio.Social;

/// <summary>
/// What a post is made from: the facts and photos of an approved draft, or of one of the agency's synced listings.
/// A listing is mapped onto the same shape, as unsaved <see cref="Draft"/> and <see cref="DraftPhoto"/> values, so the
/// writer, the reel planner and the cover frame read both the same way. Nothing here is ever saved.
/// </summary>
public sealed record PostSource(Draft Facts, IReadOnlyList<DraftPhoto> Photos, PricePeriod? PricePeriod = null)
{
    /// <summary>The source of a post, or null when its draft or listing is gone.</summary>
    public static async Task<PostSource?> LoadAsync(SocialPost post, StudioDbContext studio, CoreDbContext core, CancellationToken cancellationToken)
    {
        if (post.DraftId is { } draftId)
        {
            var draft = await studio.Drafts.AsNoTracking().SingleOrDefaultAsync(d => d.Id == draftId, cancellationToken);
            if (draft is null)
            {
                return null;
            }

            var photos = await studio.DraftPhotos.AsNoTracking().Where(p => p.DraftId == draftId && p.Status == PhotoStatus.Ready)
                .OrderBy(p => p.Position).ThenBy(p => p.Id).ToListAsync(cancellationToken);
            return new PostSource(draft, photos);
        }

        if (post.ListingId is { } listingId)
        {
            var listing = await core.Listings.AsNoTracking().Include(l => l.Photos).SingleOrDefaultAsync(l => l.Id == listingId, cancellationToken);
            return listing is null ? null : FromListing(listing);
        }

        return null;
    }

    /// <summary>The listing's facts and the photos we hold a copy of (<see cref="ListingPhotoCopier"/> makes them); a photo not copied yet can't be used.</summary>
    public static PostSource FromListing(Listing listing)
    {
        var facts = new Draft
        {
            AgencyId = listing.AgencyId,
            Id = listing.Id,
            Source = "listing",
            Note = string.Empty,
            Status = DraftStatus.Ready,
            Title = listing.Title,
            DealType = listing.DealType,
            Category = listing.Category,
            Location = listing.Location,
            // Prices are whole US dollars everywhere in posts; another currency is left out rather than mislabelled.
            PriceAmount = listing.PriceCurrency is null or "USD" ? listing.PriceAmount : null,
            AttributesJson = JsonSerializer.Serialize(listing.Attributes, JsonDefaults.Options),
            DescriptionEn = listing.Description,
        };
        var photos = listing.Photos.Where(p => p.StorageKey is not null).OrderBy(p => p.Position).ThenBy(p => p.Id).Take(ListingPhotoCopier.MaxPhotos)
            .Select(p => new DraftPhoto
            {
                AgencyId = listing.AgencyId,
                Id = p.Id,
                DraftId = null,
                Position = p.Position,
                StorageKey = p.StorageKey!,
                ContentType = p.StorageKey!.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : p.StorageKey.EndsWith(".webp", StringComparison.Ordinal) ? "image/webp" : "image/jpeg",
                Status = PhotoStatus.Ready,
            })
            .ToList();
        return new PostSource(facts, photos, listing.PricePeriod);
    }
}
