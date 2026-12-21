using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BaytReel.Assistant.Data;
using BaytReel.Assistant.Leads;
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
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Assistant.WhatsApp;

/// <param name="ApiConfigured">The server has Zernio's API key (never shown).</param>
/// <param name="WebhookUrl">The one address Zernio is told to call for every agency.</param>
public sealed record ZernioStatus(
    bool Connected,
    string? ZernioAccountId,
    string? PhoneNumber,
    bool ApiConfigured,
    bool WebhookConfigured,
    string WebhookUrl,
    DateTimeOffset? LastInboundAt,
    DateTimeOffset? LastWebhookAt,
    string? LastWebhookResult,
    DateTimeOffset? LastSendAt = null,
    string? LastSendResult = null,
    ZernioLastLead? LastLead = null,
    string? LastPayloadShape = null);

/// <summary>What became of the newest WhatsApp lead, so a missing reply can be traced: the search, then the automatic reply.</summary>
/// <param name="SearchState"><c>none</c>, <c>searching</c>, <c>done</c> or <c>failed</c>.</param>
/// <param name="SearchError">Why the search failed (for example <c>budget_exceeded</c>); null otherwise.</param>
/// <param name="Reply"><c>none</c> (no automatic message yet), <c>pending</c>, <c>sent</c> or <c>failed</c>.</param>
/// <param name="ReplyError">Why the newest automatic message was not sent; null otherwise.</param>
/// <param name="Why">The flags that decide whether BaytReel answers on its own: <c>opted_out</c>, <c>handed_off:&lt;reason&gt;</c>, <c>unreadable_message</c> or <c>pending</c>; null when none applies.</param>
public sealed record ZernioLastLead(DateTimeOffset At, string SearchState, string? SearchError, string Reply, string? ReplyError, string? Why = null);

public sealed record ConnectZernioRequest(string? ZernioAccountId, string? PhoneNumber);

public sealed record ZernioConnectLinkRequest(string? RedirectUrl);

public sealed record ZernioConnectLink(string AuthUrl);

/// <summary>What the agency's own staff see: whether WhatsApp is connected, the number, and whether the Connect button can work.</summary>
public sealed record StaffZernioStatus(bool Connected, string? PhoneNumber, bool CanConnect);

/// <summary>What the web app sends back after Zernio's connect page: the <c>zernioState</c> it was given and the account Zernio returned.</summary>
public sealed record StaffConnectZernioRequest(string? State, string? ZernioAccountId, string? PhoneNumber);

public static class ZernioErrorCodes
{
    /// <summary>The server has no Zernio API key.</summary>
    public const string NotConfigured = "zernio_not_configured";

    /// <summary>Zernio refused to start the connection or could not be reached.</summary>
    public const string ConnectFailed = "zernio_connect_failed";

    public const string AccountInUse = "zernio_account_in_use";

    /// <summary>The connect link the agency came back with is not ours, is for another agency, or has expired.</summary>
    public const string ConnectExpired = "zernio_connect_expired";
}

/// <summary>Logger category for the Zernio webhook.</summary>
public sealed class ZernioLog;

/// <summary>
/// WhatsApp through Zernio: one webhook address for every agency (Zernio calls it for each message to a connected number), found
/// agency by the Zernio account id in the payload (<c>core.channel_routes</c>, channel <c>zernio</c>). The webhook checks Zernio's
/// signature with the platform's secret, files the payload in the agency's storage, queues a job and answers at once.
/// A platform admin connects an agency by giving the Zernio account id (or sending the agency through Zernio's connect link).
/// </summary>
public static class ZernioEndpoints
{
    public const string Channel = "zernio";

    private const int MaxBodyBytes = 1024 * 1024;

    public static IEndpointRouteBuilder MapZernioEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/admin/agencies/{agencyId:guid}/zernio").WithTags("Admin").RequirePlatformAdmin();
        admin.MapGet("", Status).WithName("AdminZernio");
        admin.MapPut("", Connect).WithName("AdminConnectZernio");
        admin.MapPost("/connect-link", ConnectLink).WithName("AdminZernioConnectLink");
        admin.MapDelete("", Disconnect).WithName("AdminDisconnectZernio");
        // The agency connects its own number: Zernio's connect page, then back here with the new account id.
        var staff = app.MapGroup("/api/assistant/zernio").WithTags("Assistant").RequireAgency().RequireProduct(Product.Assistant);
        staff.MapGet("/status", StaffStatus).WithName("AssistantZernioStatus");
        staff.MapPost("/connect-link", StaffConnectLink).WithName("AssistantZernioConnectLink");
        staff.MapPost("/connect", StaffConnect).WithName("AssistantZernioConnect");
        staff.MapDelete("", StaffDisconnect).WithName("AssistantZernioDisconnect");
        app.MapPost("/api/assistant/zernio/webhook", Receive).AllowAnonymous().WithTags("Assistant").WithName("AssistantZernioReceive");
        return app;
    }

    private static string WebhookUrl(HttpContext http, WhatsAppOptions options) =>
        $"{(string.IsNullOrWhiteSpace(options.PublicBaseUrl) ? $"{http.Request.Scheme}://{http.Request.Host}" : options.PublicBaseUrl.TrimEnd('/'))}/api/assistant/zernio/webhook";

    private static async Task<ZernioStatus> StatusAsync(HttpContext http, AssistantDbContext assistant, WhatsAppOptions whatsApp, ZernioOptions zernio, CancellationToken cancellationToken)
    {
        var account = await assistant.ZernioAccounts.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        ZernioLastLead? last = null;
        var lead = await assistant.Leads.AsNoTracking().Where(l => l.Channel == LeadChannel.Whatsapp)
            .OrderByDescending(l => l.LastActivityAt).Select(l => new { l.Id, l.LastActivityAt, l.SearchState, l.SearchError, l.OptedOut, l.HandedOff, l.HandOffReason, l.AutoReplyPending }).FirstOrDefaultAsync(cancellationToken);
        if (lead is not null)
        {
            var reply = await assistant.LeadMessages.AsNoTracking().Where(m => m.LeadId == lead.Id && m.Side == MessageSide.Team && m.Automated)
                .OrderByDescending(m => m.CreatedAt).Select(m => new { m.ExternalId, m.SendError }).FirstOrDefaultAsync(cancellationToken);
            last = new ZernioLastLead(
                lead.LastActivityAt,
                lead.SearchState.ToString().ToLowerInvariant(),
                lead.SearchError,
                reply is null ? "none" : reply.SendError is not null ? "failed" : reply.ExternalId is not null ? "sent" : "pending",
                reply?.SendError,
                lead.OptedOut ? "opted_out" : lead.HandedOff ? $"handed_off:{lead.HandOffReason ?? "staff"}" : lead.AutoReplyPending ? "pending" : null);
        }

        return new ZernioStatus(
            account is not null,
            account?.ZernioAccountId,
            account?.PhoneNumber,
            zernio.Configured,
            !string.IsNullOrWhiteSpace(zernio.WebhookSecret),
            WebhookUrl(http, whatsApp),
            account?.LastInboundAt,
            account?.LastWebhookAt,
            account?.LastWebhookResult,
            account?.LastSendAt,
            account?.LastSendResult,
            last,
            account?.LastPayloadShape);
    }

    private static async Task<Results<Ok<ZernioStatus>, ProblemHttpResult>> Status(
        Guid agencyId, AdminAgencyScope scope, HttpContext http, AssistantDbContext assistant, IOptions<WhatsAppOptions> whatsApp, IOptions<ZernioOptions> zernio, CancellationToken cancellationToken)
    {
        if (!await scope.EnterAsync(agencyId, Product.Assistant, cancellationToken))
        {
            return Problems.NotFound();
        }

        return TypedResults.Ok(await StatusAsync(http, assistant, whatsApp.Value, zernio.Value, cancellationToken));
    }

    private static async Task<Results<Ok<ZernioStatus>, ValidationProblem, ProblemHttpResult>> Connect(
        Guid agencyId,
        AdminAgencyScope scope,
        ConnectZernioRequest request,
        HttpContext http,
        AssistantDbContext assistant,
        CoreDbContext core,
        IOptions<WhatsAppOptions> whatsApp,
        IOptions<ZernioOptions> zernio,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!await scope.EnterAsync(agencyId, Product.Assistant, cancellationToken))
        {
            return Problems.NotFound();
        }

        var errors = new Dictionary<string, string[]>();
        var accountId = request.ZernioAccountId?.Trim() ?? string.Empty;
        if (accountId.Length == 0)
        {
            errors["zernioAccountId"] = [ValidationCodes.Required];
        }
        else if (accountId.Length > 64 || !accountId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            errors["zernioAccountId"] = [ValidationCodes.Unsupported];
        }

        string? phone = null;
        if (!string.IsNullOrWhiteSpace(request.PhoneNumber))
        {
            if (!PhoneNumberNormalizer.TryNormalize(request.PhoneNumber, "LB", out var normalized))
            {
                errors["phoneNumber"] = [ValidationCodes.InvalidPhone];
            }
            else
            {
                phone = normalized;
            }
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        if (!await SaveAsync(assistant, core, audit, time, accountId, phone, byPlatformAdmin: true, cancellationToken))
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, ZernioErrorCodes.AccountInUse, "That Zernio account is connected to another agency.");
        }

        return TypedResults.Ok(await StatusAsync(http, assistant, whatsApp.Value, zernio.Value, cancellationToken));
    }

    /// <summary>
    /// Starts Zernio's WhatsApp connection for the agency (coexistence: the number keeps working in the WhatsApp Business app)
    /// and returns the address to open. Zernio sends the browser back to <c>redirectUrl</c> with <c>accountId</c>.
    /// </summary>
    private static async Task<Results<Ok<ZernioConnectLink>, ValidationProblem, ProblemHttpResult>> ConnectLink(
        Guid agencyId,
        AdminAgencyScope scope,
        ZernioConnectLinkRequest request,
        IOptions<ZernioOptions> zernio,
        IHttpClientFactory httpClients,
        ILogger<ZernioLog> logger,
        CancellationToken cancellationToken)
    {
        if (!await scope.EnterAsync(agencyId, Product.Assistant, cancellationToken))
        {
            return Problems.NotFound();
        }

        return await StartConnectAsync(request.RedirectUrl, null, zernio.Value, httpClients, logger, cancellationToken);
    }

    /// <summary>The Zernio connect page's address. <paramref name="state"/> is added to the return address when given.</summary>
    private static async Task<Results<Ok<ZernioConnectLink>, ValidationProblem, ProblemHttpResult>> StartConnectAsync(
        string? redirectUrl, string? state, ZernioOptions settings, IHttpClientFactory httpClients, ILogger<ZernioLog> logger, CancellationToken cancellationToken)
    {
        if (!settings.Configured || string.IsNullOrWhiteSpace(settings.ProfileId))
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, ZernioErrorCodes.NotConfigured, "Zernio isn't configured on this server.");
        }

        // The person comes back to the web app only: the address must start with the configured web address.
        if (!Uri.TryCreate(redirectUrl, UriKind.Absolute, out var redirect)
            || !Uri.TryCreate(settings.WebBaseUrl, UriKind.Absolute, out var web)
            || redirect.Scheme is not ("http" or "https")
            || !string.Equals(redirect.GetLeftPart(UriPartial.Authority), web.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["redirectUrl"] = [ValidationCodes.InvalidUrl] });
        }

        // The admin's address already says which agency to reopen; the agency's own carries the sealed token instead.
        var returnTo = state is null ? redirect.ToString() : $"{redirect.GetLeftPart(UriPartial.Path)}?zernioState={Uri.EscapeDataString(state)}";

        var url = $"{settings.ConnectBaseUrl.TrimEnd('/')}/connect/whatsapp?profileId={Uri.EscapeDataString(settings.ProfileId)}"
            + $"&redirect_url={Uri.EscapeDataString(returnTo)}&onboarding=business_app";
        using var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", settings.ApiKey);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(settings.Timeout);
        try
        {
            using var response = await httpClients.CreateClient(ZernioChannel.HttpClientName).SendAsync(message, timeout.Token);
            if (response.IsSuccessStatusCode)
            {
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                if (json.RootElement.TryGetProperty("authUrl", out var auth) && auth.GetString() is { Length: > 0 } authUrl
                    && Uri.TryCreate(authUrl, UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttps)
                {
                    return TypedResults.Ok(new ZernioConnectLink(authUrl));
                }
            }
            else
            {
                logger.LogWarning("Zernio refused the connect link ({Status})", (int)response.StatusCode);
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Zernio's connect link could not be made ({Reason})", e.GetType().Name);
        }

        return Problems.WithCode(StatusCodes.Status502BadGateway, ZernioErrorCodes.ConnectFailed, "Zernio could not start the connection.");
    }

    private static bool ValidAccountId(string id) => id.Length is > 0 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private const int ConnectStateMinutes = 60;

    private static async Task<Ok<StaffZernioStatus>> StaffStatus(AssistantDbContext assistant, IOptions<ZernioOptions> zernio, CancellationToken cancellationToken)
    {
        var account = await assistant.ZernioAccounts.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var settings = zernio.Value;
        return TypedResults.Ok(new StaffZernioStatus(account is not null, account?.PhoneNumber, settings.Configured && !string.IsNullOrWhiteSpace(settings.ProfileId)));
    }

    /// <summary>
    /// The agency's own Connect button. The return address carries a sealed, time-limited token naming this agency, so only a
    /// connection this agency started can be saved for it.
    /// </summary>
    private static async Task<Results<Ok<ZernioConnectLink>, ValidationProblem, ProblemHttpResult>> StaffConnectLink(
        ZernioConnectLinkRequest request,
        ITenantContext tenant,
        SecretProtector secrets,
        IOptions<ZernioOptions> zernio,
        IHttpClientFactory httpClients,
        ILogger<ZernioLog> logger,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var expires = time.GetUtcNow().AddMinutes(ConnectStateMinutes).ToUnixTimeSeconds();
        var state = secrets.Protect($"{tenant.AgencyId:N}|{expires}");
        return await StartConnectAsync(request.RedirectUrl, state, zernio.Value, httpClients, logger, cancellationToken);
    }

    /// <summary>Saves the account Zernio returned, for the agency named in the sealed token. The agency never types an id.</summary>
    private static async Task<Results<Ok<StaffZernioStatus>, ValidationProblem, ProblemHttpResult>> StaffConnect(
        StaffConnectZernioRequest request,
        ITenantContext tenant,
        SecretProtector secrets,
        AssistantDbContext assistant,
        CoreDbContext core,
        IOptions<ZernioOptions> zernio,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var accountId = request.ZernioAccountId?.Trim() ?? string.Empty;
        if (!ValidAccountId(accountId))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["zernioAccountId"] = [accountId.Length == 0 ? ValidationCodes.Required : ValidationCodes.Unsupported] });
        }

        if (!StateIsFor(request.State, tenant.AgencyId, secrets, time))
        {
            return Problems.WithCode(StatusCodes.Status400BadRequest, ZernioErrorCodes.ConnectExpired, "This connection was not started here, or it expired. Start it again.");
        }

        // The number Zernio shows for the connection (a display name when it isn't a phone number, which is then left out).
        string? phone = PhoneNumberNormalizer.TryNormalize(request.PhoneNumber ?? string.Empty, "LB", out var normalized) ? normalized : null;
        if (!await SaveAsync(assistant, core, audit, time, accountId, phone, byPlatformAdmin: false, cancellationToken))
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, ZernioErrorCodes.AccountInUse, "That Zernio account is connected to another agency.");
        }

        var settings = zernio.Value;
        return TypedResults.Ok(new StaffZernioStatus(true, phone, settings.Configured && !string.IsNullOrWhiteSpace(settings.ProfileId)));
    }

    private static bool StateIsFor(string? state, Guid? agencyId, SecretProtector secrets, TimeProvider time)
    {
        if (string.IsNullOrEmpty(state) || agencyId is null)
        {
            return false;
        }

        try
        {
            var parts = secrets.Unprotect(state).Split('|');
            return parts.Length == 2 && parts[0] == agencyId.Value.ToString("N")
                && long.TryParse(parts[1], out var expires) && time.GetUtcNow().ToUnixTimeSeconds() <= expires;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }

    private static async Task<NoContent> StaffDisconnect(
        AssistantDbContext assistant, CoreDbContext core, AuditLog audit, CancellationToken cancellationToken)
    {
        var account = await assistant.ZernioAccounts.SingleOrDefaultAsync(cancellationToken);
        if (account is null)
        {
            return TypedResults.NoContent();
        }

        assistant.ZernioAccounts.Remove(account);
        core.ChannelRoutes.RemoveRange(await core.ChannelRoutes.Where(r => r.Channel == Channel).ToListAsync(cancellationToken));
        await using var transaction = await core.BeginSharedTransactionAsync(assistant, cancellationToken);
        await assistant.SaveChangesAsync(cancellationToken);
        audit.Record(core, "assistant.zernio_disconnected", "zernio_account", account.AgencyId.ToString());
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Saves the agency's Zernio account and its route. False when another agency already has that Zernio account (the route key is unique
    /// across agencies). Shared by the admin's manual entry and the agency's own connect flow.
    /// </summary>
    private static async Task<bool> SaveAsync(
        AssistantDbContext assistant, CoreDbContext core, AuditLog audit, TimeProvider time, string accountId, string? phone, bool byPlatformAdmin, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var account = await assistant.ZernioAccounts.SingleOrDefaultAsync(cancellationToken);
        var created = account is null;
        if (account is null)
        {
            account = new ZernioAccount { ZernioAccountId = accountId, PhoneNumber = phone, CreatedAt = now, UpdatedAt = now };
            assistant.ZernioAccounts.Add(account);
        }
        else if (account.ZernioAccountId != accountId)
        {
            account.LastInboundAt = null;
            account.LastWebhookAt = null;
            account.LastWebhookResult = null;
        }

        account.ZernioAccountId = accountId;
        account.PhoneNumber = phone;
        account.UpdatedAt = now;

        // The agency's route: a Zernio account id belongs to one agency (the route key is unique across agencies).
        var route = await core.ChannelRoutes.SingleOrDefaultAsync(r => r.Channel == Channel, cancellationToken);
        if (route is null)
        {
            core.ChannelRoutes.Add(new ChannelRoute { Id = Guid.CreateVersion7(now), Channel = Channel, Key = accountId, CreatedAt = now });
        }
        else
        {
            route.Key = accountId;
        }

        try
        {
            await using var transaction = await core.BeginSharedTransactionAsync(assistant, cancellationToken);
            await assistant.SaveChangesAsync(cancellationToken);
            audit.Record(core, created ? "assistant.zernio_connected" : "assistant.zernio_updated", "zernio_account", account.AgencyId.ToString(),
                after: new { account.ZernioAccountId }, byPlatformAdmin: byPlatformAdmin);
            await core.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // The unique (channel, key) of the route: another agency already has this Zernio account.
            return false;
        }


        return true;
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> Disconnect(
        Guid agencyId, AdminAgencyScope scope, AssistantDbContext assistant, CoreDbContext core, AuditLog audit, CancellationToken cancellationToken)
    {
        if (!await scope.EnterAsync(agencyId, Product.Assistant, cancellationToken))
        {
            return Problems.NotFound();
        }

        var account = await assistant.ZernioAccounts.SingleOrDefaultAsync(cancellationToken);
        if (account is null)
        {
            return TypedResults.NoContent();
        }

        assistant.ZernioAccounts.Remove(account);
        core.ChannelRoutes.RemoveRange(await core.ChannelRoutes.Where(r => r.Channel == Channel).ToListAsync(cancellationToken));
        await using var transaction = await core.BeginSharedTransactionAsync(assistant, cancellationToken);
        await assistant.SaveChangesAsync(cancellationToken);
        audit.Record(core, "assistant.zernio_disconnected", "zernio_account", account.AgencyId.ToString(), byPlatformAdmin: true);
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Receive(
        HttpContext http,
        ChannelRouter router,
        AssistantDbContext assistant,
        IObjectStorage storage,
        IJobQueue jobs,
        IOptions<ZernioOptions> options,
        ILogger<ZernioLog> logger,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var secret = options.Value.WebhookSecret;
        if (string.IsNullOrWhiteSpace(secret))
        {
            logger.LogWarning("Zernio webhook: no webhook secret is configured, so nothing is accepted");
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
        if (!ValidSignature(http.Request.Headers, bytes, secret))
        {
            logger.LogWarning(
                "Zernio webhook: signature did not match (v1 header: {V1}, v2 headers: {V2}); the webhook secret in Zernio and on the server are probably different",
                http.Request.Headers.ContainsKey("X-Zernio-Signature"),
                http.Request.Headers.ContainsKey("webhook-signature"));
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
            // Other events (webhook.test, delivery receipts, posts) are not used: answer so Zernio does not retry them.
            var eventName = ZernioPayload.EventOf(doc.RootElement);
            var parsed = ZernioPayload.Parse(doc.RootElement);
            if (parsed is null || !await router.EnterAsync(Channel, parsed.AccountId, Product.Assistant, cancellationToken))
            {
                // Another event for an account we don't know is not an error worth a 404: nothing to retry.
                if (eventName != ZernioPayload.MessageReceived)
                {
                    logger.LogInformation("Zernio webhook: event {Event} is not used, so it was ignored", eventName ?? "(none)");
                    return Results.Ok();
                }

                logger.LogWarning("Zernio webhook: no agency for Zernio account {Account}, or Assistant is off for it", parsed?.AccountId ?? "(none in the payload)");
                return Results.NotFound();
            }

            var account = await assistant.ZernioAccounts.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
            if (account is null)
            {
                return Results.NotFound();
            }

            var now = time.GetUtcNow();
            if (eventName != ZernioPayload.MessageReceived || parsed.Message is null)
            {
                var reason = eventName != ZernioPayload.MessageReceived ? "ignored_event" : $"ignored_{parsed.Ignored}";
                logger.LogInformation("Zernio webhook: ignored ({Reason}, event {Event})", reason, eventName ?? "(none)");
                await assistant.ZernioAccounts.ExecuteUpdateAsync(
                    u => u.SetProperty(a => a.LastWebhookAt, now).SetProperty(a => a.LastWebhookResult, reason), cancellationToken);
                return Results.Ok();
            }

            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()[..32];
            var eventId = http.Request.Headers["X-Zernio-Event-Id"].ToString();
            if (string.IsNullOrWhiteSpace(eventId))
            {
                eventId = http.Request.Headers["webhook-id"].ToString();
            }

            var dedupe = string.IsNullOrWhiteSpace(eventId) ? hash : new string(eventId.Where(char.IsAsciiLetterOrDigit).Take(64).ToArray());
            await assistant.ZernioAccounts.ExecuteUpdateAsync(
                u => u.SetProperty(a => a.LastWebhookAt, now).SetProperty(a => a.LastWebhookResult, "accepted"), cancellationToken);

            var storageKey = StorageKeys.For(account.AgencyId, "assistant", "zernio", $"{hash}.json");
            await storage.PutAsync(storageKey, new MemoryStream(bytes), "application/json", cancellationToken);
            await jobs.EnqueueAsync(
                new ZernioInbound(storageKey),
                new EnqueueOptions { IdempotencyKey = $"assistant-zernio:{dedupe}", Priority = JobPriority.Interactive },
                cancellationToken);
            return Results.Ok();
        }
    }

    /// <summary>
    /// Zernio's v1 signature (<c>X-Zernio-Signature</c>: hex HMAC-SHA256 of the body) or its v2 one (<c>webhook-signature</c>:
    /// <c>v1,</c> and the base64 HMAC-SHA256 of <c>{webhook-id}.{webhook-timestamp}.{body}</c>), compared in constant time.
    /// </summary>
    public static bool ValidSignature(IHeaderDictionary headers, byte[] body, string secret)
    {
        var key = Encoding.UTF8.GetBytes(secret);
        var v1 = headers["X-Zernio-Signature"].ToString();
        if (!string.IsNullOrEmpty(v1))
        {
            try
            {
                return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(v1.Trim()), HMACSHA256.HashData(key, body));
            }
            catch (FormatException)
            {
                return false;
            }
        }

        var v2 = headers["webhook-signature"].ToString();
        var id = headers["webhook-id"].ToString();
        var timestamp = headers["webhook-timestamp"].ToString();
        if (string.IsNullOrEmpty(v2) || id.Length == 0 || timestamp.Length == 0)
        {
            return false;
        }

        var signed = Encoding.UTF8.GetBytes($"{id}.{timestamp}.").Concat(body).ToArray();
        // Standard Webhooks: a secret given as "whsec_<base64>" keys the HMAC with the decoded bytes; any other secret is used as text.
        var keys = new List<byte[]> { key };
        if (secret.StartsWith("whsec_", StringComparison.Ordinal))
        {
            try
            {
                keys.Insert(0, Convert.FromBase64String(secret["whsec_".Length..]));
            }
            catch (FormatException)
            {
                // Not base64 after all: the secret is used as text.
            }
        }

        foreach (var candidate in keys)
        {
            var expected = HMACSHA256.HashData(candidate, signed);
            foreach (var part in v2.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!part.StartsWith("v1,", StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    if (CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(part[3..]), expected))
                    {
                        return true;
                    }
                }
                catch (FormatException)
                {
                    // A malformed entry never matches; the next one may.
                }
            }
        }

        return false;
    }
}
