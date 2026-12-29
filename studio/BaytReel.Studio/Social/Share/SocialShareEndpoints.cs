using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using BaytReel.Studio.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BaytReel.Studio.Social.Share;

/// <param name="PostId">The post the image is for.</param>
/// <param name="SizeBytes">The JPEG's size; images over 4 MB are refused because Facebook refuses them.</param>
public sealed record ShareImageRequest(Guid PostId, long SizeBytes);

public sealed record ShareImageResponse(Guid Id, string UploadUrl, string ContentType);

/// <param name="AccountId">The connected page or account to share to.</param>
/// <param name="Caption">The text staff see and approved, as it will be posted.</param>
/// <param name="ImageIds">The uploaded JPEGs, in order (<see cref="SocialShare.MaxImages"/> at most).</param>
public sealed record ShareTarget(Guid AccountId, string? Caption, IReadOnlyList<Guid>? ImageIds);

public sealed record SharePostRequest(IReadOnlyList<ShareTarget>? Targets);

/// <param name="Status"><c>queued</c>, <c>publishing</c>, <c>published</c>, <c>failed</c> or <c>cancelled</c>.</param>
public sealed record PublicationResponse(
    Guid Id, Guid PostId, string Platform, string? AccountName, string Status, string? PublishedUrl, string? Error, string? ErrorDetail,
    DateTimeOffset CreatedAt, DateTimeOffset? PublishedAt, Guid? AccountId = null);

/// <summary>
/// Sharing an approved post to the agency's connected Facebook Pages and Instagram accounts. Nothing posts on its own: staff press
/// Publish, the request is audited, and a job hands it to Zernio. The result comes back by webhook.
/// </summary>
public static class SocialShareEndpoints
{
    public static IEndpointRouteBuilder MapSocialShareEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/studio/social").WithTags("Studio").RequireAgency().RequireProduct(Product.Studio);
        group.MapPost("/images", StartImage).RequireAgency(MemberRole.Staff).WithName("StudioSocialImage");
        group.MapPost("/posts/{postId:guid}/publish", Publish).RequireAgency(MemberRole.Staff).WithName("StudioSocialPublish");
        group.MapGet("/posts/{postId:guid}/publications", List).WithName("StudioSocialPublications");
        group.MapPost("/publications/{id:guid}/refresh", Refresh).RequireAgency(MemberRole.Staff).WithName("StudioSocialRefresh");
        return app;
    }

    internal static string ImageKey(Guid agencyId, Guid postId, Guid imageId) => $"agencies/{agencyId}/studio/share/{postId:N}/{imageId:N}.jpg";

    internal static PublicationResponse Wire(SocialPublication p) => new(
        p.Id, p.PostId, p.Platform, p.AccountName, p.Status.ToString().ToLowerInvariant(), p.PublishedUrl, p.Error, p.ErrorDetail, p.CreatedAt, p.PublishedAt, p.AccountId);

    /// <summary>A pre-signed address for the browser to PUT one JPEG it drew (the frame and photo), as with photos: files never pass through the API.</summary>
    private static async Task<Results<Ok<ShareImageResponse>, ValidationProblem, ProblemHttpResult>> StartImage(
        ShareImageRequest request, StudioDbContext studio, IObjectStorage storage, ITenantContext tenant, CancellationToken cancellationToken)
    {
        if (request.SizeBytes is <= 0 or > SocialShare.MaxImageBytes)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["sizeBytes"] = [request.SizeBytes <= 0 ? ValidationCodes.Required : ValidationCodes.TooLarge] });
        }

        if (!await studio.SocialPosts.AsNoTracking().AnyAsync(p => p.Id == request.PostId, cancellationToken))
        {
            return Problems.NotFound();
        }

        var id = Guid.CreateVersion7();
        return TypedResults.Ok(new ShareImageResponse(id, storage.PresignPut(ImageKey(tenant.AgencyId!.Value, request.PostId, id), "image/jpeg"), "image/jpeg"));
    }

    private static async Task<Results<Ok<IReadOnlyList<PublicationResponse>>, ValidationProblem, ProblemHttpResult>> Publish(
        Guid postId,
        SharePostRequest request,
        StudioDbContext studio,
        CoreDbContext core,
        IObjectStorage storage,
        ITenantContext tenant,
        IJobQueue jobs,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var post = await studio.SocialPosts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == postId, cancellationToken);
        if (post is null)
        {
            return Problems.NotFound();
        }

        if (post.Status == PostStatus.Writing)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, SocialErrorCodes.PostWriting, "The captions are still being written.");
        }

        var targets = request.Targets ?? [];
        if (targets.Count == 0)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["targets"] = [ValidationCodes.Required] });
        }

        if (targets.Count > 10 || targets.Select(t => t.AccountId).Distinct().Count() != targets.Count)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["targets"] = [ValidationCodes.NotAllowed] });
        }

        var accounts = await studio.SocialAccounts.AsNoTracking().ToDictionaryAsync(a => a.Id, cancellationToken);
        var taken = await studio.SocialPublications.AsNoTracking()
            .Where(p => p.PostId == postId && (p.Status == PublicationStatus.Queued || p.Status == PublicationStatus.Publishing || p.Status == PublicationStatus.Published))
            .Select(p => p.ZernioAccountId).ToListAsync(cancellationToken);
        var now = time.GetUtcNow();
        var publications = new List<SocialPublication>();
        foreach (var target in targets)
        {
            if (!accounts.TryGetValue(target.AccountId, out var account))
            {
                return Problems.NotFound();
            }

            if (account.NeedsReconnect)
            {
                return Problems.WithCode(StatusCodes.Status409Conflict, SocialShareErrorCodes.AccountUnavailable, "This page needs to be connected again.");
            }

            if (taken.Contains(account.ZernioAccountId))
            {
                return Problems.WithCode(StatusCodes.Status409Conflict, SocialShareErrorCodes.AlreadyShared, "This post is already shared to that page.");
            }

            var caption = target.Caption?.Trim() ?? string.Empty;
            var errors = new Dictionary<string, string[]>();
            if (caption.Length == 0)
            {
                errors["caption"] = [ValidationCodes.Required];
            }
            else if (caption.Length > SocialPostConfiguration.CaptionMaxLength)
            {
                errors["caption"] = [ValidationCodes.TooLong];
            }

            var imageIds = target.ImageIds?.Distinct().ToList() ?? [];
            if (imageIds.Count == 0)
            {
                errors["imageIds"] = [ValidationCodes.Required];
            }
            else if (imageIds.Count > SocialShare.MaxImages)
            {
                errors["imageIds"] = [ValidationCodes.TooMany];
            }

            if (errors.Count > 0)
            {
                return TypedResults.ValidationProblem(errors);
            }

            var keys = new List<string>();
            foreach (var imageId in imageIds)
            {
                var key = ImageKey(tenant.AgencyId!.Value, postId, imageId);
                switch (await CheckImageAsync(storage, key, cancellationToken))
                {
                    case ImageCheck.Missing:
                        return Problems.WithCode(StatusCodes.Status409Conflict, SocialShareErrorCodes.ImageMissing, "An image hasn't reached storage.");
                    case ImageCheck.Invalid:
                        return Problems.WithCode(StatusCodes.Status409Conflict, SocialShareErrorCodes.ImageInvalid, "An image isn't a JPEG within 4 MB.");
                }

                keys.Add(key);
            }

            publications.Add(new SocialPublication
            {
                Id = Guid.CreateVersion7(now),
                PostId = postId,
                AccountId = account.Id,
                Platform = account.Platform,
                AccountName = account.Name ?? account.Username,
                ZernioAccountId = account.ZernioAccountId,
                Caption = caption,
                ImageKeys = keys,
                Status = PublicationStatus.Queued,
                RequestedByUserId = tenant.UserId!.Value,
                CreatedAt = now,
                UpdatedAt = now,
            });
        }

        await using (var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken))
        {
            studio.SocialPublications.AddRange(publications);
            await studio.SaveChangesAsync(cancellationToken);
            foreach (var publication in publications)
            {
                audit.Record(core, "studio.post_publish_requested", "social_publication", publication.Id.ToString(),
                    after: new { publication.PostId, publication.Platform, publication.AccountName, images = publication.ImageKeys.Count });
            }

            await core.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        foreach (var publication in publications)
        {
            await jobs.EnqueueAsync(
                new PublishPublication(publication.Id),
                new EnqueueOptions { IdempotencyKey = $"studio-publish:{publication.Id:N}", Priority = JobPriority.Interactive },
                cancellationToken);
        }

        return TypedResults.Ok<IReadOnlyList<PublicationResponse>>(publications.Select(Wire).ToList());
    }

    private enum ImageCheck { Ok, Missing, Invalid }

    /// <summary>The upload exists, is within the size limit, and its bytes are a JPEG (checked by content, not by the name or header).</summary>
    private static async Task<ImageCheck> CheckImageAsync(IObjectStorage storage, string key, CancellationToken cancellationToken)
    {
        if (await storage.GetSizeAsync(key, cancellationToken) is not { } size)
        {
            return ImageCheck.Missing;
        }

        if (size is <= 0 or > SocialShare.MaxImageBytes)
        {
            return ImageCheck.Invalid;
        }

        await using var stream = await storage.OpenReadAsync(key, cancellationToken);
        if (stream is null)
        {
            return ImageCheck.Missing;
        }

        var head = new byte[3];
        var read = await stream.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, cancellationToken);
        return read == 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF ? ImageCheck.Ok : ImageCheck.Invalid;
    }

    private static async Task<Results<Ok<IReadOnlyList<PublicationResponse>>, ProblemHttpResult>> List(Guid postId, StudioDbContext studio, CancellationToken cancellationToken)
    {
        if (!await studio.SocialPosts.AsNoTracking().AnyAsync(p => p.Id == postId, cancellationToken))
        {
            return Problems.NotFound();
        }

        var items = await studio.SocialPublications.AsNoTracking().Where(p => p.PostId == postId)
            .OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).ToListAsync(cancellationToken);
        return TypedResults.Ok<IReadOnlyList<PublicationResponse>>(items.Select(Wire).ToList());
    }

    /// <summary>Asks Zernio how a post ended, for when the webhook is late or isn't set up. Staff press it; Zernio isn't waiting on us.</summary>
    private static async Task<Results<Ok<PublicationResponse>, ProblemHttpResult>> Refresh(
        Guid id, StudioDbContext studio, CoreDbContext core, ZernioSocialClient zernio, AuditLog audit, TimeProvider time, ILogger<SocialShareLog> logger, CancellationToken cancellationToken)
    {
        var publication = await studio.SocialPublications.SingleOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (publication is null)
        {
            return Problems.NotFound();
        }

        if (publication.ZernioPostId is { } postId && publication.Status == PublicationStatus.Publishing)
        {
            try
            {
                var post = await zernio.GetPostAsync(postId, cancellationToken);
                if (PublicationUpdater.ApplyPost(publication, post, time.GetUtcNow()))
                {
                    await using var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken);
                    await studio.SaveChangesAsync(cancellationToken);
                    PublicationUpdater.Audit(audit, core, publication);
                    await core.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                }
            }
            catch (ZernioApiException e)
            {
                logger.LogWarning("Zernio's post could not be read ({Status} {Code})", e.Status, e.Code ?? "-");
                return Problems.WithCode(StatusCodes.Status502BadGateway, SocialShareErrorCodes.ConnectFailed, "Zernio could not be reached.");
            }
        }

        return TypedResults.Ok(Wire(publication));
    }
}
