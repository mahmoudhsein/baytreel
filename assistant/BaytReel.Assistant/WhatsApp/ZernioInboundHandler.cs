using System.Text.Json;
using BaytReel.Assistant.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Storage;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Assistant.WhatsApp;

/// <summary>A payload Zernio sent to the webhook, filed in the agency's storage.</summary>
public sealed record ZernioInbound(string StorageKey);

/// <summary>What a Zernio <c>message.received</c> payload carries that BaytReel uses.</summary>
/// <param name="Ignored">Why there is no message: <c>no_message</c>, <c>other_platform</c>, <c>from_business</c>, <c>no_sender</c> or <c>no_phone</c>.</param>
public sealed record ZernioMessage(string AccountId, WhatsAppInboundHandler.InboundMessage? Message, string? Ignored = null);

public static class ZernioPayload
{
    public const string MessageReceived = "message.received";

    /// <summary>The event name (<c>event</c> in a v1 payload, <c>type</c> in a v2 one), or null when the payload has none.</summary>
    public static string? EventOf(JsonElement root) => Text(root, "event") ?? Text(root, "type");

    /// <summary>
    /// The object that holds <c>message</c> and <c>account</c>: the payload itself (v1), or <c>data.object</c> / <c>data</c> (v2,
    /// whose top level is only <c>id</c>, <c>type</c> and <c>data</c>).
    /// </summary>
    private static JsonElement Body(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("message", out _) || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            return root;
        }

        return data.TryGetProperty("object", out var inner) && inner.ValueKind == JsonValueKind.Object ? inner : data;
    }

    /// <summary>
    /// The Zernio account id and, when the payload is a WhatsApp message a lead sent, the message. Messages the business sent
    /// (an echo of our own reply, or a reply typed in the WhatsApp Business app) and messages from other platforms give no message.
    /// </summary>
    public static ZernioMessage? Parse(JsonElement payload)
    {
        var root = Body(payload);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("account", out var account) || account.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var accountId = Text(account, "accountId") ?? Text(account, "id");
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return null;
        }

        if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
        {
            return new ZernioMessage(accountId, null, "no_message");
        }

        var platform = Text(message, "platform");
        var direction = Text(message, "direction")?.ToLowerInvariant();
        if (platform is not null && !platform.Equals("whatsapp", StringComparison.OrdinalIgnoreCase))
        {
            return new ZernioMessage(accountId, null, "other_platform");
        }

        if (direction is "outgoing" or "outbound" or "sent")
        {
            return new ZernioMessage(accountId, null, "from_business");
        }

        var id = Text(message, "platformMessageId") ?? Text(message, "id");
        if (string.IsNullOrWhiteSpace(id) || !message.TryGetProperty("sender", out var sender) || sender.ValueKind != JsonValueKind.Object)
        {
            return new ZernioMessage(accountId, null, "no_sender");
        }

        // The phone number: sender.phoneNumber (E.164), else sender.id when it is one. A business-scoped user id is not a number.
        var from = Text(sender, "phoneNumber");
        if (string.IsNullOrWhiteSpace(from))
        {
            var senderId = Text(sender, "id");
            from = senderId is not null && senderId.TrimStart('+').All(char.IsDigit) ? senderId : null;
        }

        if (string.IsNullOrWhiteSpace(from))
        {
            return new ZernioMessage(accountId, null, "no_phone");
        }

        string? type = null;
        string? audioRef = null;
        if (message.TryGetProperty("attachments", out var attachments) && attachments.ValueKind == JsonValueKind.Array && attachments.GetArrayLength() > 0)
        {
            var audio = attachments.EnumerateArray().FirstOrDefault(a => a.ValueKind == JsonValueKind.Object && Text(a, "type") == "audio");
            if (audio.ValueKind == JsonValueKind.Object)
            {
                type = "audio";
                audioRef = Text(audio, "url");
            }
            else
            {
                type = attachments[0].ValueKind == JsonValueKind.Object ? Text(attachments[0], "type") ?? "unsupported" : "unsupported";
            }
        }

        var text = Text(message, "text")?.Trim();
        if (type is null && !string.IsNullOrEmpty(text))
        {
            type = "text";
        }

        return new ZernioMessage(accountId, new WhatsAppInboundHandler.InboundMessage(id, from, type ?? "unsupported", type == "text" ? text : null, audioRef));
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>
/// Turns what Zernio delivered into leads and messages (job <c>assistant.zernio_inbound</c>), the same way the Meta path does
/// (<see cref="WhatsAppInboundHandler.ProcessAsync"/>).
/// </summary>
public sealed class ZernioInboundHandler(AssistantDbContext assistant, IObjectStorage storage, WhatsAppInboundHandler shared) : IJobHandler<ZernioInbound>
{
    public const string JobType = "assistant.zernio_inbound";

    public async Task HandleAsync(ZernioInbound payload, JobContext context, CancellationToken cancellationToken)
    {
        var account = await assistant.ZernioAccounts.SingleOrDefaultAsync(cancellationToken);
        if (account is null)
        {
            return;
        }

        await using var stream = await storage.OpenReadAsync(payload.StorageKey, cancellationToken);
        if (stream is null)
        {
            return;
        }

        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (ZernioPayload.EventOf(doc.RootElement) != ZernioPayload.MessageReceived
            || ZernioPayload.Parse(doc.RootElement) is not { Message: { } message } parsed
            || parsed.AccountId != account.ZernioAccountId)
        {
            return;
        }

        var outcome = await shared.ProcessAsync(message, 0, now => account.LastInboundAt = now, cancellationToken);
        // What became of the message, for the admin's panel; saved with the account's last-message time.
        account.LastWebhookResult = outcome;
        await assistant.SaveChangesAsync(cancellationToken);
    }
}
