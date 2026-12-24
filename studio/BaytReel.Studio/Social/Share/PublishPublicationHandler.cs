using BaytReel.Core.Audit;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Storage;
using BaytReel.Studio.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BaytReel.Studio.Social.Share;

public sealed record PublishPublication(Guid PublicationId);

/// <summary>
/// Hands a publication that staff approved to Zernio (job <c>studio.publish_post</c>): uploads the images, then creates the post for the one
/// page. Zernio answers "accepted"; whether it was published comes from its webhook. The job can run twice: a publication already handed
/// over is left alone, and Zernio's idempotency key (the publication's id) stops a second post.
/// </summary>
public sealed class PublishPublicationHandler(
    StudioDbContext studio, CoreDbContext core, IObjectStorage storage, ZernioSocialClient zernio, AuditLog audit, TimeProvider time, ILogger<PublishPublicationHandler> logger)
    : IJobHandler<PublishPublication>
{
    public const string JobType = "studio.publish_post";

    public async Task HandleAsync(PublishPublication payload, JobContext context, CancellationToken cancellationToken)
    {
        var publication = await studio.SocialPublications.SingleOrDefaultAsync(p => p.Id == payload.PublicationId, cancellationToken)
            ?? throw new PermanentJobFailureException("The publication doesn't exist.");
        if (publication.Status != PublicationStatus.Queued)
        {
            return;
        }

        var profile = await studio.ZernioProfiles.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var account = await studio.SocialAccounts.AsNoTracking().SingleOrDefaultAsync(a => a.ZernioAccountId == publication.ZernioAccountId, cancellationToken);
        if (profile is null || account is null || account.NeedsReconnect)
        {
            await FailAsync(publication, "account_unavailable", null, cancellationToken);
            return;
        }

        try
        {
            var urls = new List<string>();
            for (var i = 0; i < publication.ImageKeys.Count; i++)
            {
                var key = publication.ImageKeys[i];
                await using var stream = await storage.OpenReadAsync(key, cancellationToken);
                if (stream is null)
                {
                    await FailAsync(publication, "image_missing", null, cancellationToken);
                    return;
                }

                var size = await storage.GetSizeAsync(key, cancellationToken) ?? 0;
                urls.Add(await zernio.UploadImageAsync(stream, size, $"{publication.Id:N}-{i + 1}.jpg", $"{publication.Id:N}-image-{i + 1}", cancellationToken));
            }

            var post = await zernio.CreatePostAsync(
                profile.ZernioProfileId, publication.Platform, publication.ZernioAccountId, publication.Caption, urls, publication.Id.ToString(), publication.Id.ToString(), cancellationToken);
            publication.ZernioPostId = post.Id;
            publication.Status = PublicationStatus.Publishing;
            publication.UpdatedAt = time.GetUtcNow();
            // A destination that already says published or failed (a very fast publish) is applied now; the webhook confirms.
            PublicationUpdater.ApplyPost(publication, post, time.GetUtcNow());
            await SaveAsync(publication, final: publication.Status != PublicationStatus.Publishing, cancellationToken);
        }
        catch (ZernioApiException e) when (!e.Retryable || context.Attempt >= context.MaxAttempts)
        {
            logger.LogWarning("Zernio refused publication {PublicationId} ({Status} {Code})", publication.Id, e.Status, e.Code ?? "-");
            await FailAsync(publication, ErrorCode(e), e.Message, cancellationToken);
        }
    }

    /// <summary>The short code the web app translates; unknown ones show as a general failure with Zernio's text.</summary>
    internal static string ErrorCode(ZernioApiException e) => e.Status == 409 ? "duplicate_content" : e.Code is { Length: > 0 } code && code.Length <= 60 ? code : "publish_failed";

    private async Task FailAsync(SocialPublication publication, string error, string? detail, CancellationToken cancellationToken)
    {
        publication.Status = PublicationStatus.Failed;
        publication.Error = error;
        publication.ErrorDetail = detail is { Length: > 500 } ? detail[..500] : detail;
        publication.UpdatedAt = time.GetUtcNow();
        await SaveAsync(publication, final: true, cancellationToken);
    }

    private async Task SaveAsync(SocialPublication publication, bool final, CancellationToken cancellationToken)
    {
        await using var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken);
        await studio.SaveChangesAsync(cancellationToken);
        if (final)
        {
            PublicationUpdater.Audit(audit, core, publication);
            await core.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }
}
