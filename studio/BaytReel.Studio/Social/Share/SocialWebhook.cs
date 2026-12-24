using System.Text.Json;
using BaytReel.Core.Audit;
using BaytReel.Core.Channels;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Security;
using BaytReel.Studio.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Studio.Social.Share;

public sealed record ProcessSocialEvent(Guid EventRowId);

/// <summary>
/// Zernio's webhook for shared posts: <c>/api/studio/social/webhook</c>. It checks the signature, finds the agency by the profile's
/// <c>externalId</c> that every event carries, stores the delivery once (Zernio's event id is the dedupe key), queues a job and answers at once.
/// Nothing slow runs in the request: Zernio gives it 5 seconds.
/// </summary>
public static class SocialWebhook
{
    private const int MaxBodyBytes = 1024 * 1024;

    public static IEndpointRouteBuilder MapSocialWebhook(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/studio/social/webhook", Receive).AllowAnonymous().WithTags("Studio").WithName("StudioSocialWebhook");
        return app;
    }

    private static async Task<IResult> Receive(
        HttpContext http,
        ChannelRouter router,
        StudioDbContext studio,
        IJobQueue jobs,
        IOptions<SocialShareOptions> options,
        ILogger<SocialShareLog> logger,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var secret = options.Value.WebhookSecret;
        if (string.IsNullOrWhiteSpace(secret))
        {
            logger.LogWarning("Social webhook: no webhook secret is configured, so nothing is accepted");
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        using var body = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await http.Request.Body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (body.Length + read > MaxBodyBytes)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            body.Write(buffer, 0, read);
        }

        var bytes = body.ToArray();
        // Anyone can reach this address: nothing is read, stored or routed before the signature matches.
        if (!ZernioWebhookSignature.IsValid(http.Request.Headers, bytes, secret))
        {
            logger.LogWarning("Social webhook: the signature did not match; the webhook secret in Zernio and on the server are probably different");
            return Results.StatusCode(StatusCodes.Status401Unauthorized);
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(bytes);
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        using (doc)
        {
            var parsed = SocialWebhookPayload.Parse(doc.RootElement, http.Request.Headers);
            if (!SocialWebhookPayload.IsUsed(parsed.Event))
            {
                // webhook.test and every event this feature doesn't use: answer so Zernio doesn't retry them.
                return Results.Ok();
            }

            var entered = false;
            foreach (var key in parsed.ProfileKeys)
            {
                if (await router.EnterAsync(SocialShare.Channel, key, Product.Studio, cancellationToken))
                {
                    entered = true;
                    break;
                }
            }

            if (!entered || parsed.EventId is null)
            {
                // An event for a profile we don't know (another product's, or a removed agency) has nothing to retry.
                logger.LogInformation("Social webhook: event {Event} has no agency or no id, so it was ignored", parsed.Event ?? "(none)");
                return Results.Ok();
            }

            var eventName = parsed.Event!;
            var row = new SocialWebhookEvent
            {
                Id = Guid.CreateVersion7(time.GetUtcNow()),
                EventId = parsed.EventId.Length > 100 ? parsed.EventId[..100] : parsed.EventId,
                Event = eventName[..Math.Min(eventName.Length, 60)],
                Payload = System.Text.Encoding.UTF8.GetString(bytes),
                ReceivedAt = time.GetUtcNow(),
            };
            studio.SocialWebhookEvents.Add(row);
            try
            {
                await studio.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Zernio retries deliveries: the same event id again is already stored.
                return Results.Ok();
            }

            await jobs.EnqueueAsync(
                new ProcessSocialEvent(row.Id),
                new EnqueueOptions { IdempotencyKey = $"studio-social-event:{row.Id:N}", Priority = JobPriority.Interactive },
                cancellationToken);
            return Results.Ok();
        }
    }
}

/// <summary>What the webhook handler needs from a Zernio delivery. Both payload versions are read: ids sit under <c>post</c> or <c>data</c>.</summary>
public sealed record SocialWebhookPayload(string? Event, string? EventId, IReadOnlyList<string> ProfileKeys, string? PostId, string? AccountId, IReadOnlyList<ZernioPostLeg> Legs, string? PostStatus)
{
    public static bool IsUsed(string? name) =>
        name is "post.published" or "post.failed" or "post.partial" or "post.cancelled" or "post.platform.published" or "post.platform.failed"
            or "account.disconnected" or "account.connected";

    public static SocialWebhookPayload Parse(JsonElement root, IHeaderDictionary headers)
    {
        var name = Str(root, "event") ?? Str(root, "type") ?? Header(headers, "X-Zernio-Event");
        var eventId = Str(root, "id") ?? Header(headers, "X-Zernio-Event-Id") ?? Header(headers, "webhook-id");

        var keys = new List<string>();
        if (root.TryGetProperty("profiles", out var profiles) && profiles.ValueKind == JsonValueKind.Array)
        {
            keys.AddRange(profiles.EnumerateArray().Select(p => Str(p, "externalId")).OfType<string>());
        }

        if (root.TryGetProperty("profile", out var profile) && Str(profile, "externalId") is { } single)
        {
            keys.Add(single);
        }

        var resource = Resource(root);
        var legs = new List<ZernioPostLeg>();
        if (resource.TryGetProperty("platforms", out var platforms) && platforms.ValueKind == JsonValueKind.Array)
        {
            foreach (var leg in platforms.EnumerateArray())
            {
                legs.Add(new ZernioPostLeg(
                    Str(leg, "platform") ?? string.Empty, Str(leg, "accountId"), Str(leg, "status") ?? string.Empty,
                    Str(leg, "publishedUrl") ?? Str(leg, "platformPostUrl"), leg.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null));
            }
        }

        var accountId = root.TryGetProperty("account", out var account) ? Str(account, "accountId") ?? Str(account, "id") : null;
        return new SocialWebhookPayload(name, eventId, keys, Str(resource, "id") ?? Str(resource, "postId"), accountId ?? Str(resource, "accountId"), legs, Str(resource, "status"));
    }

    /// <summary>The post (or account) the event is about: <c>post</c> in v1 payloads, <c>data.object</c> or <c>data</c> in v2 ones.</summary>
    private static JsonElement Resource(JsonElement root)
    {
        foreach (var name in new[] { "post", "account" })
        {
            if (root.TryGetProperty(name, out var found) && found.ValueKind == JsonValueKind.Object)
            {
                return found;
            }
        }

        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            return data.TryGetProperty("object", out var inner) && inner.ValueKind == JsonValueKind.Object ? inner : data;
        }

        return root;
    }

    private static string? Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;

    private static string? Header(IHeaderDictionary headers, string name) => headers[name].ToString() is { Length: > 0 } value ? value : null;
}

/// <summary>Applies a stored Zernio delivery (job <c>studio.social_event</c>): a post's result, or an account that disconnected.</summary>
public sealed class ProcessSocialEventHandler(StudioDbContext studio, CoreDbContext core, AuditLog audit, TimeProvider time, ILogger<ProcessSocialEventHandler> logger)
    : IJobHandler<ProcessSocialEvent>
{
    public const string JobType = "studio.social_event";

    public async Task HandleAsync(ProcessSocialEvent payload, JobContext context, CancellationToken cancellationToken)
    {
        var row = await studio.SocialWebhookEvents.SingleOrDefaultAsync(e => e.Id == payload.EventRowId, cancellationToken)
            ?? throw new PermanentJobFailureException("The webhook delivery doesn't exist.");
        if (row.ProcessedAt is not null)
        {
            return;
        }

        using var doc = JsonDocument.Parse(row.Payload);
        var parsed = SocialWebhookPayload.Parse(doc.RootElement, new HeaderDictionary());
        var now = time.GetUtcNow();
        var changed = new List<SocialPublication>();
        if (row.Event.StartsWith("account.", StringComparison.Ordinal))
        {
            if (parsed.AccountId is { } accountId && await studio.SocialAccounts.SingleOrDefaultAsync(a => a.ZernioAccountId == accountId, cancellationToken) is { } account)
            {
                account.NeedsReconnect = row.Event == "account.disconnected";
                account.UpdatedAt = now;
            }
        }
        else if (parsed.PostId is { } postId)
        {
            var publication = await studio.SocialPublications.SingleOrDefaultAsync(p => p.ZernioPostId == postId, cancellationToken);
            if (publication is not null)
            {
                var leg = parsed.Legs.FirstOrDefault(l => l.AccountId == publication.ZernioAccountId) ?? (parsed.Legs.Count == 1 ? parsed.Legs[0] : null);
                var legStatus = leg?.Status;
                // A per-platform event says its own result; the post-level ones say it for the whole post.
                if (row.Event == "post.platform.published")
                {
                    legStatus = "published";
                }
                else if (row.Event == "post.platform.failed")
                {
                    legStatus = "failed";
                }

                var postStatus = row.Event.StartsWith("post.platform.", StringComparison.Ordinal) ? null : row.Event["post.".Length..];
                if (PublicationUpdater.Apply(publication, legStatus, leg?.Url, leg?.Error, postStatus, now))
                {
                    changed.Add(publication);
                }
            }
            else
            {
                logger.LogInformation("Social event {Event} is for a post this agency didn't publish with BaytReel, so it was ignored", row.Event);
            }
        }

        row.ProcessedAt = now;
        await using var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken);
        await studio.SaveChangesAsync(cancellationToken);
        foreach (var publication in changed.Where(p => p.Status is PublicationStatus.Published or PublicationStatus.Failed))
        {
            PublicationUpdater.Audit(audit, core, publication);
        }

        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
