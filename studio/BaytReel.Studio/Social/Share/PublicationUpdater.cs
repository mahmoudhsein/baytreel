using BaytReel.Core.Audit;
using BaytReel.Core.Data;

namespace BaytReel.Studio.Social.Share;

/// <summary>How a publication changes when Zernio reports on its post (a webhook, a refresh or the publish job itself).</summary>
public static class PublicationUpdater
{
    /// <summary>Applies the destination of <paramref name="post"/> that this publication's account is. True when something changed.</summary>
    public static bool ApplyPost(SocialPublication publication, ZernioPost post, DateTimeOffset now)
    {
        var leg = post.Platforms.FirstOrDefault(l => l.AccountId == publication.ZernioAccountId)
            ?? (post.Platforms.Count == 1 ? post.Platforms[0] : null);
        if (leg is null)
        {
            return false;
        }

        return Apply(publication, leg.Status, leg.Url, leg.Error, post.Status, now);
    }

    /// <summary>
    /// Applies a destination status (<c>pending</c>, <c>publishing</c>, <c>published</c>, <c>failed</c>) or, when it says nothing useful, the post's own
    /// (<c>published</c>, <c>failed</c>, <c>partial</c>, <c>cancelled</c>). Published is final; a later failure never undoes it.
    /// </summary>
    public static bool Apply(SocialPublication publication, string? legStatus, string? url, string? error, string? postStatus, DateTimeOffset now)
    {
        if (publication.Status == PublicationStatus.Published)
        {
            return false;
        }

        var status = (legStatus ?? string.Empty).ToLowerInvariant();
        var overall = (postStatus ?? string.Empty).ToLowerInvariant();
        PublicationStatus? next = status switch
        {
            "published" => PublicationStatus.Published,
            "failed" => PublicationStatus.Failed,
            _ => overall switch
            {
                "published" => PublicationStatus.Published,
                "failed" or "partial" => PublicationStatus.Failed,
                "cancelled" => PublicationStatus.Cancelled,
                _ => null,
            },
        };
        if (next is null || next == publication.Status && publication.PublishedUrl == (url ?? publication.PublishedUrl))
        {
            return false;
        }

        publication.Status = next.Value;
        publication.UpdatedAt = now;
        if (next == PublicationStatus.Published)
        {
            publication.PublishedAt = now;
            publication.PublishedUrl = Clip(url, 500);
            publication.Error = null;
            publication.ErrorDetail = null;
        }
        else if (next == PublicationStatus.Failed)
        {
            publication.Error = "platform_failed";
            publication.ErrorDetail = Clip(error, 500);
        }
        else
        {
            publication.Error = "cancelled";
        }

        return true;
    }

    /// <summary>Audits the end of a publication (published or failed), by the system, for the agency's log.</summary>
    public static void Audit(AuditLog audit, CoreDbContext core, SocialPublication publication) =>
        audit.Record(
            core,
            publication.Status == PublicationStatus.Published ? "studio.post_published" : "studio.post_publish_failed",
            "social_publication",
            publication.Id.ToString(),
            after: new { publication.PostId, publication.Platform, publication.AccountName, status = publication.Status.ToString().ToLowerInvariant(), publication.Error });

    private static string? Clip(string? value, int max) => string.IsNullOrWhiteSpace(value) ? null : value.Length > max ? value[..max] : value;
}
