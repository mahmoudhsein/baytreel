using System.Security.Cryptography;
using BaytReel.Core.Audit;
using BaytReel.Core.Channels;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using BaytReel.Studio.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Studio.Social.Share;

/// <param name="Platform"><c>facebook</c> or <c>instagram</c>.</param>
public sealed record SocialAccountResponse(Guid Id, string Platform, string? Name, string? Username, bool NeedsReconnect, DateTimeOffset ConnectedAt);

/// <param name="CanConnect">The server has Zernio's key and the web address, so the Connect buttons can work.</param>
public sealed record SocialShareStatus(bool CanConnect, IReadOnlyList<SocialAccountResponse> Accounts);

public sealed record SocialConnectLinkRequest(string? Platform, string? RedirectUrl);

public sealed record SocialConnectLink(string AuthUrl);

public static class SocialShareErrorCodes
{
    /// <summary>The server has no Zernio key or web address.</summary>
    public const string NotConfigured = "social_not_configured";

    /// <summary>Zernio refused to start the connection or could not be reached.</summary>
    public const string ConnectFailed = "social_connect_failed";

    /// <summary>Zernio needs a payment method on the BaytReel account before it connects pages.</summary>
    public const string BillingRequired = "social_billing_required";

    public const string DisconnectFailed = "social_disconnect_failed";

    public const string AccountUnavailable = "social_account_unavailable";

    public const string AlreadyShared = "social_already_shared";

    public const string ImageMissing = "social_image_missing";

    public const string ImageInvalid = "social_image_invalid";
}

/// <summary>Logger category for sharing posts.</summary>
public sealed class SocialShareLog;

/// <summary>
/// Connecting the agency's Facebook Pages and Instagram accounts through Zernio. The agency's Zernio profile is made automatically the
/// first time it connects one; nobody makes profiles by hand. Zernio's own pages do the Facebook / Instagram login and Page picking.
/// </summary>
public static class SocialConnectEndpoints
{
    public static IEndpointRouteBuilder MapSocialConnectEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/studio/social").WithTags("Studio").RequireAgency().RequireProduct(Product.Studio);
        group.MapGet("/status", Status).WithName("StudioSocialStatus");
        group.MapPost("/connect-link", ConnectLink).RequireAgency(MemberRole.Staff).WithName("StudioSocialConnectLink");
        group.MapPost("/sync", Sync).RequireAgency(MemberRole.Staff).WithName("StudioSocialSync");
        group.MapDelete("/accounts/{id:guid}", Disconnect).RequireAgency(MemberRole.Staff).WithName("StudioSocialDisconnect");
        return app;
    }

    internal static SocialAccountResponse Wire(SocialAccount a) => new(a.Id, a.Platform, a.Name, a.Username, a.NeedsReconnect, a.ConnectedAt);

    internal static async Task<SocialShareStatus> StatusAsync(StudioDbContext studio, SocialShareOptions options, CancellationToken cancellationToken)
    {
        var accounts = await studio.SocialAccounts.AsNoTracking().OrderBy(a => a.ConnectedAt).ThenBy(a => a.Id).ToListAsync(cancellationToken);
        return new SocialShareStatus(options.CanConnect, accounts.Select(Wire).ToList());
    }

    private static async Task<Ok<SocialShareStatus>> Status(StudioDbContext studio, IOptions<SocialShareOptions> options, CancellationToken cancellationToken) =>
        TypedResults.Ok(await StatusAsync(studio, options.Value, cancellationToken));

    /// <summary>
    /// Starts the Facebook or Instagram login. Makes the agency's Zernio profile first when it has none. The person returns to
    /// <c>redirectUrl</c> (on the web app) and the web app then calls <see cref="Sync"/>.
    /// </summary>
    private static async Task<Results<Ok<SocialConnectLink>, ValidationProblem, ProblemHttpResult>> ConnectLink(
        SocialConnectLinkRequest request,
        StudioDbContext studio,
        CoreDbContext core,
        ITenantContext tenant,
        ZernioSocialClient zernio,
        IOptions<SocialShareOptions> options,
        AuditLog audit,
        TimeProvider time,
        ILogger<SocialShareLog> logger,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!settings.CanConnect)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, SocialShareErrorCodes.NotConfigured, "Sharing isn't configured on this server.");
        }

        var errors = new Dictionary<string, string[]>();
        var platform = request.Platform?.Trim().ToLowerInvariant();
        if (!SocialShare.IsPlatform(platform))
        {
            errors["platform"] = [platform is null or "" ? ValidationCodes.Required : ValidationCodes.Unsupported];
        }

        // The person comes back to the web app only: the address must start with the configured web address.
        if (!Uri.TryCreate(request.RedirectUrl, UriKind.Absolute, out var redirect)
            || !Uri.TryCreate(settings.WebBaseUrl, UriKind.Absolute, out var web)
            || redirect.Scheme is not ("http" or "https")
            || !string.Equals(redirect.GetLeftPart(UriPartial.Authority), web.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
        {
            errors["redirectUrl"] = [ValidationCodes.InvalidUrl];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        try
        {
            var profile = await EnsureProfileAsync(studio, core, tenant, zernio, audit, time, cancellationToken);
            var connection = await zernio.StartConnectionAsync(platform!, profile.ZernioProfileId, redirect!.ToString(), cancellationToken);
            if (connection.AuthUrl is { Length: > 0 } authUrl && Uri.TryCreate(authUrl, UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttps)
            {
                return TypedResults.Ok(new SocialConnectLink(authUrl));
            }

            logger.LogWarning("Zernio answered the connection with status {Status} and no login address", connection.Status);
        }
        catch (ZernioApiException e)
        {
            logger.LogWarning("Zernio could not start the {Platform} connection ({Status} {Code})", platform, e.Status, e.Code ?? "-");
            return e.Status == StatusCodes.Status402PaymentRequired || e.Code == "payment_required"
                ? Problems.WithCode(StatusCodes.Status409Conflict, SocialShareErrorCodes.BillingRequired, "Zernio needs a payment method before it connects pages.")
                : Problems.WithCode(StatusCodes.Status502BadGateway, SocialShareErrorCodes.ConnectFailed, "Zernio could not start the connection.");
        }

        return Problems.WithCode(StatusCodes.Status502BadGateway, SocialShareErrorCodes.ConnectFailed, "Zernio could not start the connection.");
    }

    /// <summary>The agency's Zernio profile, made now when it has none (and its route, so webhooks find the agency).</summary>
    internal static async Task<ZernioProfile> EnsureProfileAsync(
        StudioDbContext studio, CoreDbContext core, ITenantContext tenant, ZernioSocialClient zernio, AuditLog audit, TimeProvider time, CancellationToken cancellationToken)
    {
        if (await studio.ZernioProfiles.SingleOrDefaultAsync(cancellationToken) is { } existing)
        {
            return existing;
        }

        var now = time.GetUtcNow();
        var agencyName = await core.Agencies.AsNoTracking().Where(a => a.Id == tenant.AgencyId).Select(a => a.Name).SingleAsync(cancellationToken);
        // A random key (never the agency id) is the profile's externalId: every webhook carries it back.
        var key = "br-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        // The suffix keeps the name unique in the BaytReel Zernio team (profile names are unique per team).
        var name = $"{agencyName} ({tenant.AgencyId!.Value.ToString("N")[..6]})";
        // Retrying with the same idempotency key returns the same profile, so a failure after this call doesn't leave two.
        var profileId = await zernio.CreateProfileAsync(name.Length > 100 ? name[..100] : name, key, $"baytreel-profile-{tenant.AgencyId:N}", cancellationToken);

        var profile = new ZernioProfile { AgencyId = tenant.AgencyId!.Value, ZernioProfileId = profileId, ExternalKey = key, CreatedAt = now };
        try
        {
            await using var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken);
            studio.ZernioProfiles.Add(profile);
            await studio.SaveChangesAsync(cancellationToken);
            if (!await core.ChannelRoutes.AnyAsync(r => r.Channel == SocialShare.Channel, cancellationToken))
            {
                core.ChannelRoutes.Add(new ChannelRoute { Id = Guid.CreateVersion7(now), Channel = SocialShare.Channel, Key = key, CreatedAt = now });
            }

            audit.Record(core, "studio.social_profile_created", "zernio_profile", profileId);
            await core.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Two people pressed Connect at once and the other one saved first: use theirs.
            studio.ChangeTracker.Clear();
            core.ChangeTracker.Clear();
            return await studio.ZernioProfiles.SingleAsync(cancellationToken);
        }

        return profile;
    }

    /// <summary>
    /// Reads the accounts in the agency's Zernio profile and saves the Facebook and Instagram ones: called when the person is back from
    /// Zernio's connect page, and by the Refresh button (it also picks up accounts that need reconnecting).
    /// </summary>
    private static async Task<Results<Ok<SocialShareStatus>, ProblemHttpResult>> Sync(
        StudioDbContext studio,
        CoreDbContext core,
        ZernioSocialClient zernio,
        IOptions<SocialShareOptions> options,
        AuditLog audit,
        TimeProvider time,
        ILogger<SocialShareLog> logger,
        CancellationToken cancellationToken)
    {
        var profile = await studio.ZernioProfiles.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (profile is null || !options.Value.Configured)
        {
            return TypedResults.Ok(await StatusAsync(studio, options.Value, cancellationToken));
        }

        IReadOnlyList<ZernioAccountInfo> found;
        try
        {
            found = await zernio.ListAccountsAsync(profile.ZernioProfileId, cancellationToken);
        }
        catch (ZernioApiException e)
        {
            logger.LogWarning("Zernio's accounts could not be read ({Status} {Code})", e.Status, e.Code ?? "-");
            return Problems.WithCode(StatusCodes.Status502BadGateway, SocialShareErrorCodes.ConnectFailed, "Zernio's accounts could not be read.");
        }

        var now = time.GetUtcNow();
        var existing = await studio.SocialAccounts.ToListAsync(cancellationToken);
        var added = new List<SocialAccount>();
        foreach (var info in found.Where(i => SocialShare.IsPlatform(i.Platform) && i.ProfileId == profile.ZernioProfileId))
        {
            var account = existing.SingleOrDefault(a => a.ZernioAccountId == info.Id);
            if (account is null)
            {
                account = new SocialAccount { Id = Guid.CreateVersion7(now), Platform = info.Platform, ZernioAccountId = info.Id, ConnectedAt = now, UpdatedAt = now };
                studio.SocialAccounts.Add(account);
                added.Add(account);
            }

            account.Name = Trim(info.DisplayName ?? info.Username, 200);
            account.Username = Trim(info.Username, 200);
            account.NeedsReconnect = info.NeedsReconnection;
            account.UpdatedAt = now;
        }

        await using var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken);
        await studio.SaveChangesAsync(cancellationToken);
        foreach (var account in added)
        {
            audit.Record(core, "studio.social_account_connected", "social_account", account.Id.ToString(), after: new { account.Platform, account.Name });
        }

        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.Ok(await StatusAsync(studio, options.Value, cancellationToken));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> Disconnect(
        Guid id,
        StudioDbContext studio,
        CoreDbContext core,
        ZernioSocialClient zernio,
        AuditLog audit,
        ILogger<SocialShareLog> logger,
        CancellationToken cancellationToken)
    {
        var account = await studio.SocialAccounts.SingleOrDefaultAsync(a => a.Id == id, cancellationToken);
        if (account is null)
        {
            return Problems.NotFound();
        }

        try
        {
            // Disconnecting in Zernio first stops its per-account billing; if that fails the page stays, so the person can try again.
            await zernio.DisconnectAccountAsync(account.ZernioAccountId, cancellationToken);
        }
        catch (ZernioApiException e)
        {
            logger.LogWarning("Zernio could not disconnect an account ({Status} {Code})", e.Status, e.Code ?? "-");
            return Problems.WithCode(StatusCodes.Status502BadGateway, SocialShareErrorCodes.DisconnectFailed, "Zernio could not disconnect the page.");
        }

        // Publications keep their page's name; they only lose the link to the removed row.
        await studio.SocialPublications.Where(p => p.AccountId == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.AccountId, (Guid?)null), cancellationToken);
        await using var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken);
        studio.SocialAccounts.Remove(account);
        await studio.SaveChangesAsync(cancellationToken);
        audit.Record(core, "studio.social_account_disconnected", "social_account", account.Id.ToString(), before: new { account.Platform, account.Name });
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static string? Trim(string? value, int max) => string.IsNullOrWhiteSpace(value) ? null : value.Trim() is { } t && t.Length > max ? t[..max] : value.Trim();
}
