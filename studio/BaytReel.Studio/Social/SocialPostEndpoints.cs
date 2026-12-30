using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using BaytReel.Studio.Data;
using BaytReel.Core.Listings;
using BaytReel.Studio.Drafts;
using BaytReel.Studio.Social.Share;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Studio.Social;

/// <param name="CoverPhotoId">One of the draft's photos; the first when left out.</param>
/// <param name="Formats">The formats to make (<see cref="PostFormats"/>); an Instagram post when left out.</param>
/// <param name="DraftId">The approved draft to make the post for; leave out when <paramref name="ListingId"/> is given.</param>
/// <param name="ListingId">One of the agency's synced listings; it needs at least one photo; copies are prepared independently of caption generation.</param>
public sealed record CreatePostRequest(Guid? DraftId, Guid? CoverPhotoId, IReadOnlyList<string>? Formats = null, Guid? ListingId = null);

/// <summary>The fields staff edit; anything left out is cleared, so send the whole post.</summary>
public sealed record UpdatePostRequest(
    string? CaptionEn, string? CaptionAr, Guid? CoverPhotoId, string? StoryEn = null, string? StoryAr = null, string? FacebookEn = null, string? FacebookAr = null, IReadOnlyList<string>? Formats = null);

/// <param name="Cover">A short-lived link to the cover photo, or null when the listing has no photos.</param>
/// <param name="Formats">The formats the post was made for (<see cref="PostFormats"/>).</param>
/// <param name="Languages">The languages the post has text in: <c>en</c> and/or <c>ar</c>.</param>
public sealed record PostSummary(
    Guid Id, Guid? DraftId, string Title, string Status, string? Cover, DateTimeOffset CreatedAt,
    IReadOnlyList<string> Formats, IReadOnlyList<string> Languages, Guid? ListingId = null, IReadOnlyList<PostPlatformStatus>? Publications = null);

public sealed record PostPlatformStatus(string Platform, string Status);

/// <summary>A synced listing a post can be made for; only listings with a usable photo are offered.</summary>
public sealed record PostableSyncedListing(Guid Id, string Title, string? Ref, string? Location, string? Cover,
    string? Category = null, string? DealType = null, long? PriceAmount = null, string? PriceCurrency = null, PricePeriod? PricePeriod = null);

/// <summary>A listing that can have a post made for it: an approved draft.</summary>
public sealed record PostableListing(Guid Id, string Title, string? Cover, DateTimeOffset ApprovedAt);

public sealed record PostsOverview(IReadOnlyList<PostableListing> Listings, IReadOnlyList<PostSummary> Posts);

/// <param name="Frame">What the branded frame on the cover shows.</param>
public sealed record PostResponse(
    Guid Id,
    Guid? DraftId,
    Guid? ListingId,
    string Status,
    IReadOnlyList<string> Formats,
    string? CaptionEn,
    string? CaptionAr,
    string? StoryEn,
    string? StoryAr,
    string? FacebookEn,
    string? FacebookAr,
    Guid? CoverPhotoId,
    IReadOnlyList<PhotoResponse> Photos,
    PostFrame Frame,
    bool WriterFailed,
    string? WriterError,
    string? WriterDetail,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record PostFrame(string? AgencyNameEn, string? AgencyNameAr, string? Title, string? Location, long? PriceAmount, string? DealType, string? PrimaryColor, PricePeriod? PricePeriod = null);

/// <param name="Url">A short-lived link to the frame's photo.</param>
public sealed record ReelFrameResponse(Guid PhotoId, string Url, string TextEn, string TextAr, int Seconds);

/// <summary>The planned reel; the browser makes the video from it.</summary>
public sealed record ReelResponse(IReadOnlyList<ReelFrameResponse> Frames, int TotalSeconds);

public static class SocialErrorCodes
{
    /// <summary>Posts are made for approved listings only.</summary>
    public const string DraftNotApproved = "draft_not_approved";

    public const string ListingHasNoPhotos = "listing_has_no_photos";

    /// <summary>The captions are still being written.</summary>
    public const string PostWriting = "post_writing";
}

/// <summary>
/// Social posts for approved listings (architecture §6.2). Facts come only from the approved draft; staff edit the
/// captions, copy them and post by hand. Everything staff do is audited; nothing is published.
/// </summary>
public static class SocialPostEndpoints
{
    public static IEndpointRouteBuilder MapSocialPostEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/studio/posts").WithTags("Studio").RequireAgency().RequireProduct(Product.Studio);
        group.MapGet("", List).WithName("StudioPosts");
        group.MapGet("/listings", Listings).WithName("StudioPostListings");
        group.MapPost("", Create).RequireAgency(MemberRole.Staff).WithName("StudioCreatePost");
        group.MapGet("/{id:guid}", Get).WithName("StudioPost");
        group.MapPut("/{id:guid}", Update).RequireAgency(MemberRole.Staff).WithName("StudioUpdatePost");
        group.MapDelete("/{id:guid}", Remove).RequireAgency(MemberRole.Staff).WithName("StudioRemovePost");
        group.MapGet("/{id:guid}/reel", Reel).WithName("StudioPostReel");
        group.MapPost("/{id:guid}/rewrite", Rewrite).RequireAgency(MemberRole.Staff).WithName("StudioRewritePost");
        return app;
    }

    private static async Task<Ok<PostsOverview>> List(StudioDbContext studio, CoreDbContext core, IObjectStorage storage, CancellationToken cancellationToken)
    {
        var approved = await studio.Drafts.AsNoTracking().Where(d => d.Status == DraftStatus.Ready)
            .OrderByDescending(d => d.DecidedAt).ThenByDescending(d => d.Id).Take(50).ToListAsync(cancellationToken);
        var posts = await studio.SocialPosts.AsNoTracking().OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).Take(50).ToListAsync(cancellationToken);
        var postIds = posts.Select(p => p.Id).ToList();
        var publicationRows = await studio.SocialPublications.AsNoTracking().Where(p => postIds.Contains(p.PostId))
            .Select(p => new { p.PostId, p.Platform, p.ZernioAccountId, p.Status, p.CreatedAt, p.Id }).ToListAsync(cancellationToken);
        // Use the latest attempt per account, not an older failure from before a successful retry.
        var publicationStates = publicationRows.GroupBy(p => p.PostId).ToDictionary(g => g.Key, g => (IReadOnlyList<PostPlatformStatus>)g
            .GroupBy(p => p.Platform).Select(platform =>
            {
                var latest = platform.GroupBy(p => p.ZernioAccountId).Select(a => a.OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).First().Status).ToList();
                var state = latest.Any(s => s is PublicationStatus.Queued or PublicationStatus.Publishing) ? "publishing"
                    : latest.Any(s => s is PublicationStatus.Failed or PublicationStatus.Cancelled) ? "failed" : "published";
                return new PostPlatformStatus(platform.Key, state);
            }).ToList());
        var draftIds = approved.Select(d => d.Id).Concat(posts.Where(p => p.DraftId != null).Select(p => p.DraftId!.Value)).Distinct().ToList();
        var listingIds = posts.Where(p => p.ListingId != null).Select(p => p.ListingId!.Value).Distinct().ToList();
        var listings = await core.Listings.AsNoTracking().Include(l => l.Photos).Where(l => listingIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, cancellationToken);
        var covers = (await studio.DraftPhotos.AsNoTracking().Where(p => p.DraftId != null && draftIds.Contains(p.DraftId.Value))
                .OrderBy(p => p.Position).ThenBy(p => p.Id).ToListAsync(cancellationToken))
            .GroupBy(p => p.DraftId!.Value).ToDictionary(g => g.Key, g => g.ToList());
        var titles = await studio.Drafts.AsNoTracking().Where(d => draftIds.Contains(d.Id))
            .Select(d => new { d.Id, d.Title, d.Note }).ToDictionaryAsync(d => d.Id, cancellationToken);

        string? CoverUrl(Guid draftId, Guid? chosen)
        {
            var photos = covers.GetValueOrDefault(draftId);
            var photo = photos?.FirstOrDefault(p => p.Id == chosen) ?? photos?.FirstOrDefault();
            return photo is null ? null : storage.PresignGet(photo.StorageKey);
        }

        string Title(Guid draftId) => titles.TryGetValue(draftId, out var t) ? t.Title ?? FirstLine(t.Note) : string.Empty;

        string PostTitle(SocialPost p) => p.DraftId is { } d ? Title(d) : listings.TryGetValue(p.ListingId!.Value, out var l) ? l.Title ?? l.Ref ?? string.Empty : string.Empty;

        string? PostCover(SocialPost p)
        {
            if (p.DraftId is { } d)
            {
                return CoverUrl(d, p.CoverPhotoId);
            }

            if (!listings.TryGetValue(p.ListingId!.Value, out var l))
            {
                return null;
            }

            var photos = PostSource.FromListing(l).Photos;
            var photo = photos.FirstOrDefault(x => x.Id == p.CoverPhotoId) ?? photos.FirstOrDefault();
            return photo is null ? null : storage.PresignGet(photo.StorageKey);
        }

        return TypedResults.Ok(new PostsOverview(
            approved.Select(d => new PostableListing(d.Id, Title(d.Id), CoverUrl(d.Id, null), d.DecidedAt ?? d.UpdatedAt)).ToList(),
            posts.Select(p => new PostSummary(p.Id, p.DraftId, PostTitle(p), Wire(p.Status), PostCover(p), p.CreatedAt,
                VisibleFormats(p), Languages(p), p.ListingId, publicationStates.GetValueOrDefault(p.Id) ?? [])).ToList()));
    }

    /// <summary>The agency's active synced listings that have at least one photo, newest first; listings without photos are left out.</summary>
    private static async Task<Ok<IReadOnlyList<PostableSyncedListing>>> Listings(
        string? search, CoreDbContext core, IObjectStorage storage, CancellationToken cancellationToken)
    {
        var query = core.Listings.AsNoTracking().Where(l => l.Status == ListingStatus.Active && l.Photos.Any());
        if (search?.Trim() is { Length: > 0 } text)
        {
            var like = "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            query = query.Where(l => EF.Functions.ILike(l.Title ?? string.Empty, like) || EF.Functions.ILike(l.Ref ?? string.Empty, like) || EF.Functions.ILike(l.Location ?? string.Empty, like));
        }

        var found = await query.OrderByDescending(l => l.UpdatedAt).ThenByDescending(l => l.Id).Take(50).Include(l => l.Photos).ToListAsync(cancellationToken);
        IReadOnlyList<PostableSyncedListing> items = found.Select(l =>
        {
            // Shown as the site's own picture until our copy exists.
            var first = l.Photos.OrderBy(p => p.Position).ThenBy(p => p.Id).First();
            return new PostableSyncedListing(l.Id, l.Title ?? l.Ref ?? string.Empty, l.Ref, l.Location, first.StorageKey is { } key ? storage.PresignGet(key) : first.SourceUrl,
                l.Category, l.DealType, l.PriceAmount, l.PriceCurrency, l.PricePeriod);
        }).ToList();
        return TypedResults.Ok(items);
    }

    // Older posts saved all formats even when only one was selected. Don't advertise empty formats when text exists for another.
    private static IReadOnlyList<string> VisibleFormats(SocialPost p)
    {
        var all = PostFormats.Split(p.Formats);
        if (p.Status == PostStatus.Writing) return all;
        var withText = all.Where(f => f switch
        {
            PostFormats.InstagramPost => !string.IsNullOrWhiteSpace(p.CaptionEn) || !string.IsNullOrWhiteSpace(p.CaptionAr),
            PostFormats.InstagramStory => !string.IsNullOrWhiteSpace(p.StoryEn) || !string.IsNullOrWhiteSpace(p.StoryAr),
            PostFormats.FacebookPost => !string.IsNullOrWhiteSpace(p.FacebookEn) || !string.IsNullOrWhiteSpace(p.FacebookAr),
            _ => false,
        }).ToList();
        return withText.Count > 0 ? withText : all;
    }

    private static IReadOnlyList<string> Languages(SocialPost p)
    {
        var languages = new List<string>();
        if (!string.IsNullOrWhiteSpace(p.CaptionEn) || !string.IsNullOrWhiteSpace(p.StoryEn) || !string.IsNullOrWhiteSpace(p.FacebookEn)) languages.Add("en");
        if (!string.IsNullOrWhiteSpace(p.CaptionAr) || !string.IsNullOrWhiteSpace(p.StoryAr) || !string.IsNullOrWhiteSpace(p.FacebookAr)) languages.Add("ar");
        return languages;
    }

    private static async Task<Results<Ok<PostResponse>, ValidationProblem, ProblemHttpResult>> Create(
        CreatePostRequest request, StudioDbContext studio, CoreDbContext core, IObjectStorage storage, ITenantContext tenant, IJobQueue jobs,
        AuditLog audit, TimeProvider time, CancellationToken cancellationToken)
    {
        if ((request.DraftId is null) == (request.ListingId is null))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["draftId"] = [ValidationCodes.Required] });
        }

        Guid[] photoIds;
        var preparePhotos = false;
        if (request.DraftId is { } draftId)
        {
            var draft = await studio.Drafts.AsNoTracking().SingleOrDefaultAsync(d => d.Id == draftId, cancellationToken);
            if (draft is null)
            {
                return Problems.NotFound();
            }

            if (draft.Status != DraftStatus.Ready)
            {
                return Problems.WithCode(StatusCodes.Status409Conflict, SocialErrorCodes.DraftNotApproved, "Make posts for approved listings only.");
            }

            photoIds = await studio.DraftPhotos.AsNoTracking().Where(p => p.DraftId == draftId).Select(p => p.Id).ToArrayAsync(cancellationToken);
        }
        else
        {
            var listing = await core.Listings.AsNoTracking().Include(l => l.Photos).SingleOrDefaultAsync(l => l.Id == request.ListingId, cancellationToken);
            if (listing is null)
            {
                return Problems.NotFound();
            }

            var photos = listing.Photos.OrderBy(p => p.Position).ThenBy(p => p.Id).Take(ListingPhotoCopier.MaxPhotos).ToList();
            photoIds = photos.Select(p => p.Id).ToArray();
            preparePhotos = photos.Any(p => p.StorageKey is null);
            if (photoIds.Length == 0)
            {
                return Problems.WithCode(StatusCodes.Status409Conflict, SocialErrorCodes.ListingHasNoPhotos, "This listing has no photos to make a post from.");
            }
        }

        if (request.CoverPhotoId is { } cover && !photoIds.Contains(cover))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["coverPhotoId"] = [ValidationCodes.NotAllowed] });
        }

        var formats = PostFormats.Normalize(request.Formats ?? [PostFormats.InstagramPost]);
        if (formats is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["formats"] = [ValidationCodes.NotAllowed] });
        }

        var now = time.GetUtcNow();
        var post = new SocialPost
        {
            Formats = string.Join(',', formats),
            Id = Guid.CreateVersion7(now),
            DraftId = request.DraftId,
            ListingId = request.ListingId,
            CoverPhotoId = request.CoverPhotoId,
            Status = preparePhotos ? PostStatus.Writing : PostStatus.Ready,
            CreatedByUserId = tenant.UserId!.Value,
            CreatedAt = now,
            UpdatedAt = now,
        };
        await using (var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken))
        {
            studio.SocialPosts.Add(post);
            await studio.SaveChangesAsync(cancellationToken);
            audit.Record(core, "studio.post_created", "social_post", post.Id.ToString(), after: new { post.Id, post.DraftId, post.ListingId });
            await core.SaveChangesAsync(cancellationToken);
            // Preparing photos is independent of the paid caption writer.
            if (preparePhotos)
            {
                await jobs.EnqueueAsync(
                    new WritePost(post.Id, PrepareOnly: true),
                    new EnqueueOptions { IdempotencyKey = $"studio-post-photos:{post.Id:N}", Priority = JobPriority.Interactive },
                    cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }

        return TypedResults.Ok(await ResponseAsync(post, studio, core, storage, tenant, cancellationToken));
    }

    private static async Task<Results<Ok<PostResponse>, ProblemHttpResult>> Get(
        Guid id, StudioDbContext studio, CoreDbContext core, IObjectStorage storage, ITenantContext tenant, CancellationToken cancellationToken)
    {
        var post = await studio.SocialPosts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, cancellationToken);
        return post is null ? Problems.NotFound() : TypedResults.Ok(await ResponseAsync(post, studio, core, storage, tenant, cancellationToken));
    }

    private static async Task<Results<Ok<ReelResponse>, ProblemHttpResult>> Reel(
        Guid id, StudioDbContext studio, CoreDbContext core, IObjectStorage storage, CancellationToken cancellationToken)
    {
        var post = await studio.SocialPosts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (post is null)
        {
            return Problems.NotFound();
        }

        var source = await PostSource.LoadAsync(post, studio, core, cancellationToken);
        if (source is null)
        {
            return Problems.NotFound();
        }

        var (draft, photos) = (source.Facts, source.Photos);
        var profile = await core.AgencyProfiles.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var contact = profile?.WhatsAppNumber ?? profile?.OfficePhones.FirstOrDefault();
        var plan = ReelPlanner.Plan(draft, photos, post.CoverPhotoId, contact);
        var byId = photos.ToDictionary(p => p.Id);
        return TypedResults.Ok(new ReelResponse(
            plan.Frames.Select(f => new ReelFrameResponse(f.PhotoId, storage.PresignGet(byId[f.PhotoId].StorageKey), f.TextEn, f.TextAr, f.Seconds)).ToList(),
            plan.TotalSeconds));
    }

    private static async Task<Results<Ok<PostResponse>, ValidationProblem, ProblemHttpResult>> Update(
        Guid id, UpdatePostRequest request, StudioDbContext studio, CoreDbContext core, IObjectStorage storage, ITenantContext tenant,
        AuditLog audit, TimeProvider time, CancellationToken cancellationToken)
    {
        var post = await studio.SocialPosts.SingleOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (post is null)
        {
            return Problems.NotFound();
        }

        if (post.Status == PostStatus.Writing)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, SocialErrorCodes.PostWriting, "The captions are still being written.");
        }

        var errors = new Dictionary<string, string[]>();
        var formats = request.Formats is null ? PostFormats.Split(post.Formats) : PostFormats.Normalize(request.Formats);
        if (formats is null) errors["formats"] = [ValidationCodes.NotAllowed];
        CheckLength(errors, "captionEn", request.CaptionEn);
        CheckLength(errors, "captionAr", request.CaptionAr);
        CheckLength(errors, "storyEn", request.StoryEn, SocialPostConfiguration.StoryMaxLength);
        CheckLength(errors, "storyAr", request.StoryAr, SocialPostConfiguration.StoryMaxLength);
        CheckLength(errors, "facebookEn", request.FacebookEn);
        CheckLength(errors, "facebookAr", request.FacebookAr);
        if (request.CoverPhotoId is { } cover && !((await PostSource.LoadAsync(post, studio, core, cancellationToken))?.Photos.Any(p => p.Id == cover) ?? false))
        {
            errors["coverPhotoId"] = [ValidationCodes.NotAllowed];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var before = new { post.CaptionEn, post.CaptionAr, post.StoryEn, post.StoryAr, post.FacebookEn, post.FacebookAr, post.CoverPhotoId, post.Formats };
        post.Formats = string.Join(',', formats!);
        post.CaptionEn = formats!.Contains(PostFormats.InstagramPost) ? Blank(request.CaptionEn) : null;
        post.CaptionAr = formats!.Contains(PostFormats.InstagramPost) ? Blank(request.CaptionAr) : null;
        post.StoryEn = formats!.Contains(PostFormats.InstagramStory) ? Blank(request.StoryEn) : null;
        post.StoryAr = formats!.Contains(PostFormats.InstagramStory) ? Blank(request.StoryAr) : null;
        post.FacebookEn = formats!.Contains(PostFormats.FacebookPost) ? Blank(request.FacebookEn) : null;
        post.FacebookAr = formats!.Contains(PostFormats.FacebookPost) ? Blank(request.FacebookAr) : null;
        post.CoverPhotoId = request.CoverPhotoId;
        post.UpdatedAt = time.GetUtcNow();
        await using (var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken))
        {
            await studio.SaveChangesAsync(cancellationToken);
            audit.Record(core, "studio.post_edited", "social_post", post.Id.ToString(), before: before, after: new { post.CaptionEn, post.CaptionAr, post.StoryEn, post.StoryAr, post.FacebookEn, post.FacebookAr, post.CoverPhotoId, post.Formats });
            await core.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return TypedResults.Ok(await ResponseAsync(post, studio, core, storage, tenant, cancellationToken));
    }

    /// <summary>Deletes a post and its texts; the listing's draft and photos stay.</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> Remove(
        Guid id, StudioDbContext studio, CoreDbContext core, AuditLog audit, CancellationToken cancellationToken)
    {
        var post = await studio.SocialPosts.SingleOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (post is null)
        {
            return Problems.NotFound();
        }

        if (post.Status == PostStatus.Writing)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, SocialErrorCodes.PostWriting, "The captions are still being written.");
        }

        await using var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken);
        studio.SocialPosts.Remove(post);
        await studio.SaveChangesAsync(cancellationToken);
        audit.Record(core, "studio.post_deleted", "social_post", post.Id.ToString(), before: new { post.Id, post.DraftId, post.ListingId, post.Formats });
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>Explicitly generates captions or writes them again; old captions stay if generation fails.</summary>
    private static async Task<Results<Ok<PostResponse>, ProblemHttpResult>> Rewrite(
        Guid id, StudioDbContext studio, CoreDbContext core, IObjectStorage storage, ITenantContext tenant, IJobQueue jobs,
        AuditLog audit, TimeProvider time, CancellationToken cancellationToken)
    {
        var post = await studio.SocialPosts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (post is null)
        {
            return Problems.NotFound();
        }

        if (post.Status == PostStatus.Writing)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, SocialErrorCodes.PostWriting, "The captions are still being written.");
        }

        var now = time.GetUtcNow();
        await using (var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken))
        {
            // Claim the ready post atomically: simultaneous clicks must not queue two paid calls.
            var claimed = await studio.SocialPosts.Where(p => p.Id == id && p.Status == PostStatus.Ready)
                .ExecuteUpdateAsync(setters => setters.SetProperty(p => p.Status, PostStatus.Writing)
                    .SetProperty(p => p.UpdatedAt, now), cancellationToken);
            if (claimed == 0)
            {
                return Problems.WithCode(StatusCodes.Status409Conflict, SocialErrorCodes.PostWriting, "The captions are still being written.");
            }

            audit.Record(core, "studio.post_rewrite_requested", "social_post", post.Id.ToString());
            await core.SaveChangesAsync(cancellationToken);
            await jobs.EnqueueAsync(
                new WritePost(post.Id),
                new EnqueueOptions { IdempotencyKey = $"studio-post:{post.Id:N}:{Guid.NewGuid():N}", Priority = JobPriority.Interactive },
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        post.Status = PostStatus.Writing;
        post.UpdatedAt = now;
        return TypedResults.Ok(await ResponseAsync(post, studio, core, storage, tenant, cancellationToken));
    }

    private static async Task<PostResponse> ResponseAsync(
        SocialPost post, StudioDbContext studio, CoreDbContext core, IObjectStorage storage, ITenantContext tenant, CancellationToken cancellationToken)
    {
        var source = await PostSource.LoadAsync(post, studio, core, cancellationToken) ?? throw new InvalidOperationException("The post's draft or listing is gone.");
        var (draft, photos) = (source.Facts, source.Photos);
        var profile = await core.AgencyProfiles.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var agencyName = await core.Agencies.AsNoTracking().Where(a => a.Id == tenant.AgencyId).Select(a => a.Name).SingleOrDefaultAsync(cancellationToken);
        return new PostResponse(
            post.Id, post.DraftId, post.ListingId, Wire(post.Status), VisibleFormats(post), post.CaptionEn, post.CaptionAr, post.StoryEn, post.StoryAr, post.FacebookEn, post.FacebookAr,
            photos.FirstOrDefault(p => p.Id == post.CoverPhotoId)?.Id ?? photos.FirstOrDefault()?.Id,
            photos.Select(p => new PhotoResponse(p.Id, PhotoEndpoints.Wire(p.Status), storage.PresignGet(p.StorageKey))).ToList(),
            new PostFrame(profile?.DisplayNameEn ?? agencyName, profile?.DisplayNameAr, draft.Title, draft.Location, draft.PriceAmount, draft.DealType, profile?.PrimaryColor, source.PricePeriod),
            post.WriterError is not null, post.WriterError, post.WriterDetail, post.CreatedAt, post.UpdatedAt);
    }

    private static void CheckLength(Dictionary<string, string[]> errors, string field, string? value, int max = SocialPostConfiguration.CaptionMaxLength)
    {
        if (value is not null && value.Trim().Length > max)
        {
            errors[field] = [ValidationCodes.TooLong];
        }
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string FirstLine(string note)
    {
        var line = note.Split('\n', 2)[0].Trim();
        return line.Length > 80 ? line[..80] : line;
    }

    private static string Wire(PostStatus status) => status == PostStatus.Ready ? "ready" : "writing";
}
