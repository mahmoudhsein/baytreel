using BaytReel.Core.Data;
using BaytReel.Core.Listings;
using BaytReel.Core.Sources;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BaytReel.Studio.Social;

/// <summary>
/// Keeps our own copy of a synced listing's first photos, so a post's cover and reel can be drawn in the browser
/// (another site's pictures can't be). Runs in the worker, once per photo: a photo that already has a copy is skipped.
/// Every download goes through <see cref="ISafeFetcher"/> and is checked by size and by the file's own first bytes.
/// </summary>
public sealed class ListingPhotoCopier(CoreDbContext core, ISafeFetcher fetcher, IObjectStorage storage, ITenantContext tenant, ILogger<ListingPhotoCopier> logger)
{
    /// <summary>How many of a listing's photos a post can use.</summary>
    public const int MaxPhotos = 6;

    /// <summary>Copies what is missing; a photo that can't be fetched or isn't a picture is skipped and tried again next time.</summary>
    public async Task EnsureAsync(Guid listingId, CancellationToken cancellationToken)
    {
        var agencyId = tenant.AgencyId ?? throw new InvalidOperationException("No agency is set.");
        var photos = await core.ListingPhotos.Where(p => p.ListingId == listingId).OrderBy(p => p.Position).ThenBy(p => p.Id).Take(MaxPhotos).ToListAsync(cancellationToken);
        foreach (var photo in photos.Where(p => p.StorageKey is null))
        {
            try
            {
                if (!Uri.TryCreate(photo.SourceUrl, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
                {
                    continue;
                }

                var result = await fetcher.GetAsync(url, [url.IdnHost], cancellationToken);
                var extension = result.IsSuccess ? Sniff(result.Body) : null;
                if (extension is null)
                {
                    continue;
                }

                var key = StorageKeys.For(agencyId, "listings", listingId.ToString("N"), photo.Id.ToString("N") + extension.Value.Extension);
                await storage.PutAsync(key, new MemoryStream(result.Body), extension.Value.ContentType, cancellationToken);
                photo.StorageKey = key;
                await core.SaveChangesAsync(cancellationToken);
            }
            catch (Exception e) when (e is FetchException or HttpRequestException or IOException)
            {
                logger.LogInformation("A photo of listing {ListingId} could not be copied: {Reason}", listingId, e is FetchException f ? f.Code : e.GetType().Name);
            }
        }
    }

    /// <summary>The picture type from the file's first bytes (JPEG, PNG or WebP); null for anything else.</summary>
    public static (string Extension, string ContentType)? Sniff(ReadOnlySpan<byte> body) => body switch
    {
        [0xFF, 0xD8, 0xFF, ..] => (".jpg", "image/jpeg"),
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] => (".png", "image/png"),
        [(byte)'R', (byte)'I', (byte)'F', (byte)'F', _, _, _, _, (byte)'W', (byte)'E', (byte)'B', (byte)'P', ..] => (".webp", "image/webp"),
        _ => null,
    };
}
