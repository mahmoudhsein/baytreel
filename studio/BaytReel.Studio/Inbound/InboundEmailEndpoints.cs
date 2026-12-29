using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BaytReel.Core.Jobs;
using BaytReel.Core.Mail;
using BaytReel.Core.Products;
using BaytReel.Core.Storage;
using BaytReel.Studio.Drafts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace BaytReel.Studio.Inbound;

/// <summary>
/// Inbound email through Postmark (architecture §6.1). <c>Studio:Inbound:Password</c> is the secret Postmark sends as
/// the webhook's basic-auth password. Email intake is deferred unless explicitly enabled with Studio:Inbound:Enabled.
/// </summary>
public sealed class StudioInboundOptions
{
    public const string SectionName = "Studio:Inbound";

    public bool Enabled { get; set; }

    public string Username { get; set; } = "postmark";

    public string? Password { get; set; }

    /// <summary>Postmark allows up to 35 MB per message, attachments included.</summary>
    public long MaxBytes { get; set; } = 40 * 1024 * 1024;
}

/// <summary>What the job needs; the mail itself waits in storage.</summary>
public sealed record ProcessInboundEmail(string StorageKey, string Hash, Guid? SenderUserId);

/// <summary>
/// The webhook Postmark calls for every mail sent to an agency's address. It checks the secret, files the raw mail in
/// the agency's storage, queues the job and answers at once: nothing slow happens while Postmark waits.
/// </summary>
public static class InboundEmailEndpoints
{
    public const string Path = "/api/studio/inbound/postmark";

    public static IEndpointRouteBuilder MapInboundEmailEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(Path, Receive).WithTags("Studio").WithName("StudioInboundPostmark").AllowAnonymous();
        return app;
    }

    private static async Task<IResult> Receive(
        HttpContext http,
        InboundMailRouter router,
        IObjectStorage storage,
        IJobQueue jobs,
        IOptions<StudioInboundOptions> inbound,
        IOptions<StudioInboxOptions> inbox,
        CancellationToken cancellationToken)
    {
        var settings = inbound.Value;
        var domain = inbox.Value.InboxDomain?.Trim().ToLowerInvariant();
        if (!settings.Enabled || string.IsNullOrEmpty(settings.Password) || string.IsNullOrEmpty(domain))
        {
            return Results.NotFound();
        }

        if (!Authorized(http.Request.Headers.Authorization.ToString(), settings))
        {
            http.Response.Headers.WWWAuthenticate = "Basic realm=\"inbound\"";
            return Results.StatusCode(StatusCodes.Status401Unauthorized);
        }

        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = settings.MaxBytes;
        }

        using var body = new MemoryStream();
        await http.Request.Body.CopyToAsync(body, cancellationToken);
        JsonDocument mail;
        try
        {
            mail = JsonDocument.Parse(body.ToArray());
        }
        catch (JsonException)
        {
            return Results.BadRequest();
        }

        using (mail)
        {
            var root = mail.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Results.BadRequest();
            }

            var slug = AddressSlug(root, domain);
            if (slug is null)
            {
                return Results.Ok();
            }

            var route = await router.EnterAsync(slug, Sender(root), SenderPassedChecks(root), Product.Studio, cancellationToken);
            if (route is null)
            {
                // Unknown address, suspended agency or Studio off: answer 200 so Postmark doesn't retry, and drop it.
                return Results.Ok();
            }

            var messageId = Text(root, "MessageID") ?? Convert.ToHexString(SHA256.HashData(body.ToArray()));
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(messageId))).ToLowerInvariant()[..32];
            var key = StorageKeys.For(route.AgencyId, "studio", "inbound", $"{hash}.json");
            body.Position = 0;
            await storage.PutAsync(key, body, "application/json", cancellationToken);
            await jobs.EnqueueAsync(
                new ProcessInboundEmail(key, hash, route.SenderUserId),
                new EnqueueOptions { IdempotencyKey = $"studio-email:{hash}", Priority = JobPriority.Interactive },
                cancellationToken);
        }

        return Results.Ok();
    }

    private static bool Authorized(string header, StudioInboundOptions settings)
    {
        if (!header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Compare hashes, so the comparison takes the same time whatever was sent.
        var given = SHA256.HashData(Encoding.UTF8.GetBytes(header[6..].Trim()));
        var expected = SHA256.HashData(Encoding.UTF8.GetBytes(Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.Username}:{settings.Password}"))));
        return CryptographicOperations.FixedTimeEquals(given, expected);
    }

    /// <summary>The part before the @ of the first recipient on our domain (a "+tag" is ignored), or null.</summary>
    private static string? AddressSlug(JsonElement mail, string domain)
    {
        var candidates = new List<string?> { Text(mail, "OriginalRecipient") };
        if (mail.TryGetProperty("ToFull", out var to) && to.ValueKind == JsonValueKind.Array)
        {
            candidates.AddRange(to.EnumerateArray().Select(t => Text(t, "Email")));
        }

        foreach (var candidate in candidates)
        {
            var address = candidate?.Trim().ToLowerInvariant();
            var at = address?.LastIndexOf('@') ?? -1;
            if (address is null || at <= 0 || address[(at + 1)..] != domain)
            {
                continue;
            }

            var local = address[..at];
            var plus = local.IndexOf('+');
            return plus >= 0 ? local[..plus] : local;
        }

        return null;
    }

    private static string? Sender(JsonElement mail) =>
        mail.TryGetProperty("FromFull", out var from) && from.ValueKind == JsonValueKind.Object ? Text(from, "Email") : Text(mail, "From");

    /// <summary>Postmark's SPF verdict, when it sent one: a mail that didn't pass can't claim to be from a colleague.</summary>
    private static bool SenderPassedChecks(JsonElement mail)
    {
        if (!mail.TryGetProperty("Headers", out var headers) || headers.ValueKind != JsonValueKind.Array)
        {
            return true;
        }

        foreach (var header in headers.EnumerateArray())
        {
            if (string.Equals(Text(header, "Name"), "Received-SPF", StringComparison.OrdinalIgnoreCase))
            {
                return Text(header, "Value")?.TrimStart().StartsWith("pass", StringComparison.OrdinalIgnoreCase) == true;
            }
        }

        return true;
    }

    internal static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
