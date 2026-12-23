using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using BaytReel.Studio.Data;
using BaytReel.Studio.Drafts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Studio.Social;

/// <param name="CoverPhotoId">One of the draft's photos; the first when left out.</param>
/// <param name="Formats">The formats to make (<see cref="PostFormats"/>); an Instagram post when left out.</param>
public sealed record CreatePostRequest(Guid DraftId, Guid? CoverPhotoId, IReadOnlyList<string>? Formats = null);

/// <summary>The fields staff edit; anything left out is cleared, so send the whole post.</summary>
public sealed record UpdatePostRequest(
    string? CaptionEn, string? CaptionAr, Guid? CoverPhotoId, string? StoryEn = null, string? StoryAr = null, string? FacebookEn = null, string? FacebookAr = null);

/// <param name="Cover">A short-lived link to the cover photo, or null when the listing has no photos.</param>
/// <param name="Formats">The formats the post was made for (<see cref="PostFormats"/>).</param>
/// <param name="Languages">The languages the post has text in: <c>en</c> and/or <c>ar</c>.</param>
public sealed record PostSummary(
    Guid Id, Guid DraftId, string Title, string Status, string? Cover, DateTimeOffset CreatedAt,
    IReadOnlyList<string> Formats, IReadOnlyList<string> Languages);

/// <summary>A listing that can have a post made for it: an approved draft.</summary>
public sealed record PostableListing(Guid Id, string Title, string? Cover, DateTimeOffset ApprovedAt);

public sealed record PostsOverview(IReadOnlyList<PostableListing> Listings, IReadOnlyList<PostSummary> Posts);

/// <param name="Frame">What the branded frame on the cover shows.</param>
public sealed record PostResponse(
    Guid Id,
    Guid DraftId,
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

public sealed record PostFrame(string? AgencyNameEn, string? AgencyNameAr, string? Title, string? Location, long? PriceAmount, string? DealType, string? PrimaryColor);

/// <param name="Url">A short-lived link to the frame's photo.</param>
public sealed record ReelFrameResponse(Guid PhotoId, string Url, string TextEn, string TextAr, int Seconds);

/// <summary>The planned reel; the browser makes the video from it.</summary>
public sealed record ReelResponse(IReadOnlyList<ReelFrameResponse> Frames, int TotalSeconds);

public static class SocialErrorCodes
{
    /// <summary>Posts are made for approved listings only.</summary>
    public const string DraftNotApproved = "draft_not_approved";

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
        group.MapPost("", Create).RequireAgency(MemberRole.Staff).WithName("StudioCreatePost");
        group.MapGet("/{id:guid}", Get).WithName("StudioPost");
        group.MapPut("/{id:guid}", Update).RequireAgency(MemberRole.Staff).WithName("StudioUpdatePost");
        group.MapDelete("/{id:guid}", Remove).RequireAgency(MemberRole.Staff).WithName("StudioRemovePost");
        group.MapGet("/{id:guid}/reel", Reel).WithName("StudioPostReel");
        group.MapPost("/{id:guid}/rewrite", Rewrite).RequireAgency(MemberRole.Staff).WithName("StudioRewritePost");
        return app;
    }

    private static async Task<Ok<PostsOverview>> List(StudioDbContext studio, IObjectStorage storage, CancellationToken cancellationToken)
    {
        var approved = await studio.Drafts.AsNoTracking().Where(d => d.Status == DraftStatus.Ready)
            .OrderByDescending(d => d.DecidedAt).ThenByDescending(d => d.Id).Take(50).ToListAsync(cancellationToken);
        var posts = await studio.SocialPosts.AsNoTracking().OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).Take(50).ToListAsync(cancellationToken);
        var draftIds = approved.Select(d => d.Id).Concat(posts.Select(p => p.DraftId)).Distinct().ToList();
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

        return TypedResults.Ok(new PostsOverview(
            approved.Select(d => new PostableListing(d.Id, Title(d.Id), CoverUrl(d.Id, null), d.DecidedAt ?? d.UpdatedAt)).ToList(),
            posts.Select(p => new PostSummary(p.Id, p.DraftId, Title(p.DraftId), Wire(p.Status), CoverUrl(p.DraftId, p.CoverPhotoId), p.CreatedAt,
                p.Formats.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), Languages(p))).ToList()));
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
        var draft = await studio.Drafts.AsNoTracking().SingleOrDefaultAsync(d => d.Id == request.DraftId, cancellationToken);
        if (draft is null)
        {
            return Problems.NotFound();
        }

        if (draft.Status != DraftStatus.Ready)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, SocialErrorCodes.DraftNotApproved, "Make posts for approved listings only.");
        }

        if (request.CoverPhotoId is { } cover && !await studio.DraftPhotos.AnyAsync(p => p.Id == cover && p.DraftId == draft.Id, cancellationToken))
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
            DraftId = draft.Id,
            CoverPhotoId = request.CoverPhotoId,
            Status = PostStatus.Writing,
            CreatedByUserId = tenant.UserId!.Value,
            CreatedAt = now,
            UpdatedAt = now,
        };
        await using (var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken))
        {
            studio.SocialPosts.Add(post);
            await studio.SaveChangesAsync(cancellationToken);
            audit.Record(core, "studio.post_created", "social_post", post.Id.ToString(), after: new { post.Id, post.DraftId });
            await core.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        await jobs.EnqueueAsync(
            new WritePost(post.Id),
            new EnqueueOptions { IdempotencyKey = $"studio-post:{post.Id:N}", Priority = JobPriority.Interactive },
            cancellationToken);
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

        var draft = await studio.Drafts.AsNoTracking().SingleAsync(d => d.Id == post.DraftId, cancellationToken);
        var photos = await studio.DraftPhotos.AsNoTracking().Where(p => p.DraftId == draft.Id && p.Status == PhotoStatus.Ready).ToListAsync(cancellationToken);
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
        CheckLength(errors, "captionEn", request.CaptionEn);
        CheckLength(errors, "captionAr", request.CaptionAr);
        CheckLength(errors, "storyEn", request.StoryEn, SocialPostConfiguration.StoryMaxLength);
        CheckLength(errors, "storyAr", request.StoryAr, SocialPostConfiguration.StoryMaxLength);
        CheckLength(errors, "facebookEn", request.FacebookEn);
        CheckLength(errors, "facebookAr", request.FacebookAr);
        if (request.CoverPhotoId is { } cover && !await studio.DraftPhotos.AnyAsync(p => p.Id == cover && p.DraftId == post.DraftId, cancellationToken))
        {
            errors["coverPhotoId"] = [ValidationCodes.NotAllowed];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var before = new { post.CaptionEn, post.CaptionAr, post.StoryEn, post.StoryAr, post.FacebookEn, post.FacebookAr, post.CoverPhotoId };
        post.CaptionEn = Blank(request.CaptionEn);
        post.CaptionAr = Blank(request.CaptionAr);
        post.StoryEn = Blank(request.StoryEn);
        post.StoryAr = Blank(request.StoryAr);
        post.FacebookEn = Blank(request.FacebookEn);
        post.FacebookAr = Blank(request.FacebookAr);
        post.CoverPhotoId = request.CoverPhotoId;
        post.UpdatedAt = time.GetUtcNow();
        await using (var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken))
        {
            await studio.SaveChangesAsync(cancellationToken);
            audit.Record(core, "studio.post_edited", "social_post", post.Id.ToString(), before: before, after: new { post.CaptionEn, post.CaptionAr, post.StoryEn, post.StoryAr, post.FacebookEn, post.FacebookAr, post.CoverPhotoId });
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
        audit.Record(core, "studio.post_deleted", "social_post", post.Id.ToString(), before: new { post.Id, post.DraftId, post.Formats });
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>Writes the captions again; what staff typed is replaced when the new ones arrive.</summary>
    private static async Task<Results<Ok<PostResponse>, ProblemHttpResult>> Rewrite(
        Guid id, StudioDbContext studio, CoreDbContext core, IObjectStorage storage, ITenantContext tenant, IJobQueue jobs,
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

        post.Status = PostStatus.Writing;
        post.UpdatedAt = time.GetUtcNow();
        await using (var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken))
        {
            await studio.SaveChangesAsync(cancellationToken);
            audit.Record(core, "studio.post_rewrite_requested", "social_post", post.Id.ToString());
            await core.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        await jobs.EnqueueAsync(
            new WritePost(post.Id),
            new EnqueueOptions { IdempotencyKey = $"studio-post:{post.Id:N}:{post.UpdatedAt.UtcTicks}", Priority = JobPriority.Interactive },
            cancellationToken);
        return TypedResults.Ok(await ResponseAsync(post, studio, core, storage, tenant, cancellationToken));
    }

    private static async Task<PostResponse> ResponseAsync(
        SocialPost post, StudioDbContext studio, CoreDbContext core, IObjectStorage storage, ITenantContext tenant, CancellationToken cancellationToken)
    {
        var draft = await studio.Drafts.AsNoTracking().SingleAsync(d => d.Id == post.DraftId, cancellationToken);
        var photos = await studio.DraftPhotos.AsNoTracking().Where(p => p.DraftId == draft.Id).OrderBy(p => p.Position).ThenBy(p => p.Id).ToListAsync(cancellationToken);
        var profile = await core.AgencyProfiles.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var agencyName = await core.Agencies.AsNoTracking().Where(a => a.Id == tenant.AgencyId).Select(a => a.Name).SingleOrDefaultAsync(cancellationToken);
        return new PostResponse(
            post.Id, post.DraftId, Wire(post.Status), PostFormats.Split(post.Formats), post.CaptionEn, post.CaptionAr, post.StoryEn, post.StoryAr, post.FacebookEn, post.FacebookAr,
            photos.FirstOrDefault(p => p.Id == post.CoverPhotoId)?.Id ?? photos.FirstOrDefault()?.Id,
            photos.Select(p => new PhotoResponse(p.Id, PhotoEndpoints.Wire(p.Status), storage.PresignGet(p.StorageKey))).ToList(),
            new PostFrame(profile?.DisplayNameEn ?? agencyName, profile?.DisplayNameAr, draft.Title, draft.Location, draft.PriceAmount, draft.DealType, profile?.PrimaryColor),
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
