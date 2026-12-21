using System.Security.Cryptography;
using System.Text;
using BaytReel.Assistant.Data;
using BaytReel.Core.Audit;
using BaytReel.Core.Channels;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Security;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Assistant.WhatsApp;

/// <param name="Connected">The agency has saved its number's details.</param>
/// <param name="WebhookUrl">What the agency types into Meta as the callback address.</param>
/// <param name="VerifyToken">What the agency types into Meta as the verify token.</param>
/// <param name="WebhookVerifiedAt">When Meta confirmed the address.</param>
/// <param name="LastInboundAt">When a lead's message last arrived.</param>
public sealed record WhatsAppStatus(
    bool Connected,
    string? PhoneNumberId,
    string? BusinessAccountId,
    string? WebhookUrl,
    string? VerifyToken,
    DateTimeOffset? WebhookVerifiedAt,
    DateTimeOffset? LastInboundAt,
    DateTimeOffset? LastWebhookAt = null,
    string? LastWebhookResult = null);

/// <summary>What agency staff see: WhatsApp is connected (saved and confirmed by Meta) or not.</summary>
public sealed record StaffWhatsAppStatus(bool Connected);

/// <summary>The details from Meta. A token or secret left out keeps the saved one (needed the first time).</summary>
public sealed record ConnectWhatsAppRequest(string? PhoneNumberId, string? BusinessAccountId, string? AccessToken, string? AppSecret);

/// <summary>Logger category for the webhook.</summary>
public sealed class WhatsAppLog;

public static class WhatsAppErrorCodes
{
    /// <summary>The first save needs the access token and the app secret.</summary>
    public const string CredentialsRequired = "whatsapp_credentials_required";
}

/// <summary>
/// An agency's own WhatsApp number, connected by hand by a platform admin (docs/assistant-plan.md, step 6), and the webhook Meta calls for
/// every message to it. The webhook checks Meta's signature, files the payload in the agency's storage, queues a job and
/// answers at once: nothing slow happens while Meta waits.
/// </summary>
public static class WhatsAppEndpoints
{
    public const string Channel = "whatsapp";

    private const int MaxBodyBytes = 1024 * 1024;

    public static IEndpointRouteBuilder MapWhatsAppEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/assistant/whatsapp").WithTags("Assistant");
        // The Meta connection is a platform-admin matter: agency staff never see or change it.
        var admin = app.MapGroup("/api/admin/agencies/{agencyId:guid}/whatsapp").WithTags("Admin").RequirePlatformAdmin();
        admin.MapGet("", Status).WithName("AdminWhatsApp");
        admin.MapPut("", Connect).WithName("AdminConnectWhatsApp");
        admin.MapPost("/check", Check).WithName("AdminCheckWhatsApp");
        admin.MapDelete("", Disconnect).WithName("AdminDisconnectWhatsApp");
        // Agency staff only learn whether WhatsApp works: no ids, tokens or reasons.
        var staff = app.MapGroup("/api/assistant/whatsapp").WithTags("Assistant").RequireAgency().RequireProduct(Product.Assistant);
        staff.MapGet("/status", StaffStatus).WithName("AssistantWhatsAppStatus");
        group.MapGet("/webhook/{key}", Verify).AllowAnonymous().WithName("AssistantWhatsAppVerify");
        group.MapPost("/webhook/{key}", Receive).AllowAnonymous().WithName("AssistantWhatsAppReceive");
        return app;
    }

    private static string WebhookUrl(HttpContext http, WhatsAppOptions options, string key)
    {
        var baseUrl = string.IsNullOrWhiteSpace(options.PublicBaseUrl) ? $"{http.Request.Scheme}://{http.Request.Host}" : options.PublicBaseUrl.TrimEnd('/');
        return $"{baseUrl}/api/assistant/whatsapp/webhook/{key}";
    }

    private static async Task<WhatsAppStatus> StatusAsync(HttpContext http, AssistantDbContext assistant, WhatsAppOptions options, CancellationToken cancellationToken)
    {
        var account = await assistant.WhatsAppAccounts.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return account is null
            ? new WhatsAppStatus(false, null, null, null, null, null, null)
            : new WhatsAppStatus(
                true, account.PhoneNumberId, account.BusinessAccountId, WebhookUrl(http, options, account.WebhookKey), account.VerifyToken,
                account.WebhookVerifiedAt, account.LastInboundAt, account.LastWebhookAt, account.LastWebhookResult);
    }

    private static async Task<Ok<StaffWhatsAppStatus>> StaffStatus(AssistantDbContext assistant, CancellationToken cancellationToken)
    {
        var account = await assistant.WhatsAppAccounts.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return TypedResults.Ok(new StaffWhatsAppStatus(account?.WebhookVerifiedAt is not null || await assistant.ZernioAccounts.AnyAsync(cancellationToken)));
    }

    private static async Task<Results<Ok<WhatsAppStatus>, ProblemHttpResult>> Status(
        Guid agencyId, AdminAgencyScope scope, HttpContext http, AssistantDbContext assistant, IOptions<WhatsAppOptions> options, CancellationToken cancellationToken)
    {
        if (!await scope.EnterAsync(agencyId, Product.Assistant, cancellationToken))
        {
            return Problems.NotFound();
        }

        return TypedResults.Ok(await StatusAsync(http, assistant, options.Value, cancellationToken));
    }

    private static async Task<Results<Ok<WhatsAppStatus>, ValidationProblem, ProblemHttpResult>> Connect(
        Guid agencyId,
        AdminAgencyScope scope,
        ConnectWhatsAppRequest request,
        HttpContext http,
        AssistantDbContext assistant,
        CoreDbContext core,
        SecretProtector secrets,
        WhatsAppSubscription subscription,
        IOptions<WhatsAppOptions> options,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!await scope.EnterAsync(agencyId, Product.Assistant, cancellationToken))
        {
            return Problems.NotFound();
        }

        var errors = new Dictionary<string, string[]>();
        var phoneNumberId = request.PhoneNumberId?.Trim() ?? string.Empty;
        if (phoneNumberId.Length is 0 or > 40 || !phoneNumberId.All(char.IsDigit))
        {
            errors["phoneNumberId"] = [phoneNumberId.Length == 0 ? ValidationCodes.Required : ValidationCodes.Unsupported];
        }

        var businessAccountId = string.IsNullOrWhiteSpace(request.BusinessAccountId) ? null : request.BusinessAccountId.Trim();
        if (businessAccountId is not null && (businessAccountId.Length > 40 || !businessAccountId.All(char.IsDigit)))
        {
            errors["businessAccountId"] = [ValidationCodes.Unsupported];
        }

        var token = string.IsNullOrWhiteSpace(request.AccessToken) ? null : request.AccessToken.Trim();
        var secret = string.IsNullOrWhiteSpace(request.AppSecret) ? null : request.AppSecret.Trim();
        if (token?.Length > 1500)
        {
            errors["accessToken"] = [ValidationCodes.TooLong];
        }

        if (secret?.Length > 200)
        {
            errors["appSecret"] = [ValidationCodes.TooLong];
        }

        var account = await assistant.WhatsAppAccounts.SingleOrDefaultAsync(cancellationToken);
        if (account is null)
        {
            if (token is null)
            {
                errors["accessToken"] = [ValidationCodes.Required];
            }

            if (secret is null)
            {
                errors["appSecret"] = [ValidationCodes.Required];
            }
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var now = time.GetUtcNow();
        var created = account is null;
        if (account is null)
        {
            account = new WhatsAppAccount
            {
                PhoneNumberId = phoneNumberId,
                AccessTokenProtected = secrets.Protect(token!),
                AppSecretProtected = secrets.Protect(secret!),
                VerifyToken = RandomToken(24),
                WebhookKey = RandomToken(24),
                CreatedAt = now,
                UpdatedAt = now,
            };
            assistant.WhatsAppAccounts.Add(account);
            core.ChannelRoutes.Add(new ChannelRoute { Id = Guid.CreateVersion7(now), Channel = Channel, Key = account.WebhookKey, CreatedAt = now });
        }

        if (!created && account.PhoneNumberId != phoneNumberId)
        {
            // A different number is a new connection: Meta has to confirm the address again.
            account.WebhookVerifiedAt = null;
            account.LastInboundAt = null;
        }

        account.PhoneNumberId = phoneNumberId;
        account.BusinessAccountId = businessAccountId;
        if (token is not null)
        {
            account.AccessTokenProtected = secrets.Protect(token);
        }

        if (secret is not null)
        {
            account.AppSecretProtected = secrets.Protect(secret);
        }

        account.UpdatedAt = now;
        await using (var transaction = await core.BeginSharedTransactionAsync(assistant, cancellationToken))
        {
            await assistant.SaveChangesAsync(cancellationToken);
            // Never the token or the secret in the audit log.
            audit.Record(core, created ? "assistant.whatsapp_connected" : "assistant.whatsapp_updated", "whatsapp_account", account.AgencyId.ToString(),
                after: new { account.PhoneNumberId, TokenChanged = token is not null, SecretChanged = secret is not null }, byPlatformAdmin: true);
            await core.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        // Meta sends nothing until the business account is subscribed to the app.
        if (account.BusinessAccountId is not null)
        {
            await subscription.SubscribeAsync(account.BusinessAccountId, secrets.Unprotect(account.AccessTokenProtected), cancellationToken);
        }

        return TypedResults.Ok(await StatusAsync(http, assistant, options.Value, cancellationToken));
    }

    /// <summary>The connection test: asks Meta (with the saved token) about the token, the number and the app subscription, and judges the webhook.</summary>
    private static async Task<Results<Ok<WhatsAppCheck>, NotFound, ProblemHttpResult>> Check(
        Guid agencyId, AdminAgencyScope scope, AssistantDbContext assistant, SecretProtector secrets, WhatsAppSubscription subscription, CancellationToken cancellationToken)
    {
        if (!await scope.EnterAsync(agencyId, Product.Assistant, cancellationToken))
        {
            return Problems.NotFound();
        }

        var account = await assistant.WhatsAppAccounts.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (account is null)
        {
            return TypedResults.NotFound();
        }

        return TypedResults.Ok(await subscription.CheckAsync(
            account.BusinessAccountId,
            account.PhoneNumberId,
            secrets.Unprotect(account.AccessTokenProtected),
            new WebhookState(account.WebhookVerifiedAt, account.LastWebhookAt, account.LastWebhookResult),
            cancellationToken));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> Disconnect(
        Guid agencyId, AdminAgencyScope scope, AssistantDbContext assistant, CoreDbContext core, AuditLog audit, CancellationToken cancellationToken)
    {
        if (!await scope.EnterAsync(agencyId, Product.Assistant, cancellationToken))
        {
            return Problems.NotFound();
        }

        var account = await assistant.WhatsAppAccounts.SingleOrDefaultAsync(cancellationToken);
        if (account is null)
        {
            return TypedResults.NoContent();
        }

        assistant.WhatsAppAccounts.Remove(account);
        var routes = await core.ChannelRoutes.Where(r => r.Channel == Channel).ToListAsync(cancellationToken);
        core.ChannelRoutes.RemoveRange(routes);
        await using var transaction = await core.BeginSharedTransactionAsync(assistant, cancellationToken);
        await assistant.SaveChangesAsync(cancellationToken);
        audit.Record(core, "assistant.whatsapp_disconnected", "whatsapp_account", account.AgencyId.ToString(), byPlatformAdmin: true);
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>Meta's check when the agency adds the webhook: answer with its challenge when the verify token is right.</summary>
    private static async Task<IResult> Verify(
        string key,
        [FromQuery(Name = "hub.mode")] string? mode,
        [FromQuery(Name = "hub.verify_token")] string? token,
        [FromQuery(Name = "hub.challenge")] string? challenge,
        ChannelRouter router,
        AssistantDbContext assistant,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!await router.EnterAsync(Channel, key, Product.Assistant, cancellationToken))
        {
            return Results.NotFound();
        }

        var account = await assistant.WhatsAppAccounts.SingleOrDefaultAsync(cancellationToken);
        if (account is null || mode != "subscribe" || string.IsNullOrEmpty(challenge) || !SameText(token, account.VerifyToken))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        account.WebhookVerifiedAt = time.GetUtcNow();
        await assistant.SaveChangesAsync(cancellationToken);
        return Results.Text(challenge, "text/plain");
    }

    private static async Task<IResult> Receive(
        string key,
        HttpContext http,
        ChannelRouter router,
        AssistantDbContext assistant,
        SecretProtector secrets,
        IObjectStorage storage,
        IJobQueue jobs,
        ILogger<WhatsAppLog> logger,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!await router.EnterAsync(Channel, key, Product.Assistant, cancellationToken))
        {
            logger.LogWarning("WhatsApp webhook: unknown key or Assistant is off for the agency");
            return Results.NotFound();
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

        var account = await assistant.WhatsAppAccounts.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (account is null)
        {
            return Results.NotFound();
        }

        // Meta signs the exact bytes with the app secret; anything else is refused before it is read or stored.
        if (!ValidSignature(http.Request.Headers["X-Hub-Signature-256"].ToString(), body.ToArray(), secrets.Unprotect(account.AppSecretProtected)))
        {
            logger.LogWarning("WhatsApp webhook: signature did not match; the saved app secret is probably not this Meta app's secret");
            await RecordAsync(assistant, "bad_signature", time.GetUtcNow(), cancellationToken);
            return Results.StatusCode(StatusCodes.Status401Unauthorized);
        }

        logger.LogInformation("WhatsApp webhook: payload received ({Bytes} bytes)", body.Length);
        await RecordAsync(assistant, "accepted", time.GetUtcNow(), cancellationToken);

        var hash = Convert.ToHexString(SHA256.HashData(body.ToArray())).ToLowerInvariant()[..32];
        var storageKey = StorageKeys.For(account.AgencyId, "assistant", "whatsapp", $"{hash}.json");
        body.Position = 0;
        await storage.PutAsync(storageKey, body, "application/json", cancellationToken);
        await jobs.EnqueueAsync(
            new WhatsAppInbound(storageKey),
            new EnqueueOptions { IdempotencyKey = $"assistant-wa:{hash}", Priority = JobPriority.Interactive },
            cancellationToken);
        return Results.Ok();
    }

    private static Task<int> RecordAsync(AssistantDbContext assistant, string result, DateTimeOffset now, CancellationToken cancellationToken) =>
        assistant.WhatsAppAccounts.ExecuteUpdateAsync(
            u => u.SetProperty(a => a.LastWebhookAt, now).SetProperty(a => a.LastWebhookResult, result), cancellationToken);

    /// <summary><c>sha256=</c> and the hex HMAC-SHA256 of the body, compared in constant time.</summary>
    public static bool ValidSignature(string header, byte[] body, string appSecret)
    {
        if (!header.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(appSecret), body);
        try
        {
            return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(header[7..]), expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool SameText(string? given, string expected) =>
        given is not null && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(given)), SHA256.HashData(Encoding.UTF8.GetBytes(expected)));

    private static string RandomToken(int bytes) => Convert.ToHexString(RandomNumberGenerator.GetBytes(bytes)).ToLowerInvariant();
}
