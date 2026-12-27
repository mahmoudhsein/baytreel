using System.Text.Json;
using BaytReel.Assistant.Data;
using BaytReel.Assistant.Leads;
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
        if (root.ValueKind != JsonValueKind.Object) return null;
        // v1 (and legacy wrapped payloads) have an account and nested message.
        // Current v2 webhooks have the message itself in data.object and its accountId on that object.
        var nested = root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object;
        var accountId = root.TryGetProperty("account", out var account) && account.ValueKind == JsonValueKind.Object
            ? Text(account, "accountId") ?? Text(account, "id") : Text(root, "accountId");
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return null;
        }

        if (!nested)
        {
            if (Text(root, "direction") is null) return new ZernioMessage(accountId, null, "no_message");
            message = root;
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
        var hasSender = message.TryGetProperty("sender", out var sender) && sender.ValueKind == JsonValueKind.Object;
        var senderId = hasSender ? Text(sender, "id") : Text(message, "senderId");
        var from = hasSender ? Text(sender, "phoneNumber") : Text(message, "senderPhoneNumber");
        if (string.IsNullOrWhiteSpace(id) || (!hasSender && string.IsNullOrWhiteSpace(senderId) && string.IsNullOrWhiteSpace(from)))
        {
            return new ZernioMessage(accountId, null, "no_sender");
        }

        // The phone number: sender.phoneNumber (E.164), else sender.id when it is one. A business-scoped user id is not a number.
        if (string.IsNullOrWhiteSpace(from))
        {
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
            var audio = attachments.EnumerateArray().FirstOrDefault(IsAudio);
            if (audio.ValueKind == JsonValueKind.Object)
            {
                type = "audio";
                audioRef = AudioReference(audio);
            }
            else
            {
                type = attachments[0].ValueKind == JsonValueKind.Object ? Text(attachments[0], "type") ?? "unsupported" : "unsupported";
            }
        }

        // Some webhook formats expose the audio object itself rather than an attachment array.
        if (type is null && IsAudio(message))
        {
            type = "audio";
            audioRef = message.TryGetProperty("audio", out var audio) && audio.ValueKind == JsonValueKind.Object
                ? AudioReference(audio, includeOwnId: true) : AudioReference(message);
        }

        var text = TextOf(message) ?? CarouselActions.CallbackTitle(message);
        // Current v2 has metadata beside data.object; v1 has it beside message. Other webhook variants put
        // the action on message.metadata or expose Meta's button payload directly.
        var envelope = !nested && payload.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object ? data : root;
        if (envelope.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object
            && metadata.TryGetProperty("standby", out var standby) && standby.ValueKind == JsonValueKind.True)
            return new ZernioMessage(accountId, null, "standby");

        var cardActionId = CarouselActions.CallbackId(envelope, message, root);
        if (CarouselActions.TryParse(cardActionId, out var visit, out _))
        {
            type = "text";
            text ??= CarouselActions.Label(ReplyLocale.English, visit);
        }
        else if (CarouselActions.TryParseTitle(text, out _))
        {
            type = "text";
        }
        if (type is null && !string.IsNullOrEmpty(text))
        {
            type = "text";
        }

        // Zernio's internal conversation ID (not the platform thread ID or the sender's number).
        var conversationId = Text(message, "conversationId");
        if (string.IsNullOrWhiteSpace(conversationId) && envelope.TryGetProperty("conversation", out var conversation) && conversation.ValueKind == JsonValueKind.Object)
            conversationId = Text(conversation, "id");
        var profileName = hasSender ? Text(sender, "name") ?? Text(sender, "displayName") : Text(message, "senderName");
        return new ZernioMessage(accountId, new WhatsAppInboundHandler.InboundMessage(id, from, type ?? "unsupported", type == "text" ? text : null, audioRef, conversationId, cardActionId, profileName));
    }

    private static bool IsAudio(JsonElement node)
    {
        if (node.ValueKind != JsonValueKind.Object) return false;
        var type = Text(node, "type") ?? Text(node, "messageType") ?? Text(node, "attachmentType");
        if (type?.ToLowerInvariant() is "audio" or "voice" or "voice_note" or "voicenote") return true;
        var mime = Text(node, "mimeType") ?? Text(node, "mime_type") ?? Text(node, "contentType");
        if (mime?.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) == true) return true;
        return node.TryGetProperty("payload", out var payload) && payload.ValueKind == JsonValueKind.Object
            && (Text(payload, "mime_type") ?? Text(payload, "mimeType"))?.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) == true;
    }

    private static string? AudioReference(JsonElement node, bool includeOwnId = false)
    {
        // Zernio documents attachments[].payload.id as the Meta media identifier. Prefer it over
        // the attachment URL, which can omit the accountId required by the download endpoint.
        if (node.TryGetProperty("payload", out var payload) && payload.ValueKind == JsonValueKind.Object)
        {
            var id = Text(payload, "id") ?? Text(payload, "mediaId");
            if (!string.IsNullOrWhiteSpace(id)) return id;
        }

        return Text(node, "mediaId") ?? Text(node, "media_id") ?? (includeOwnId ? Text(node, "id") : null) ?? Text(node, "url");
    }

    /// <summary>The words of the message: <c>text</c>, else <c>body</c>, <c>content</c> or <c>caption</c>; a text given as an object uses its <c>body</c>.</summary>
    private static string? TextOf(JsonElement message)
    {
        foreach (var name in new[] { "text", "body", "content", "message", "caption" })
        {
            if (!message.TryGetProperty(name, out var value))
            {
                continue;
            }

            var found = value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : value.ValueKind == JsonValueKind.Object ? Text(value, "body") ?? Text(value, "text") : null;
            if (!string.IsNullOrWhiteSpace(found))
            {
                return found.Trim();
            }
        }

        return null;
    }

    /// <summary>
    /// What the message object looks like, for the admin when a message cannot be read: the names of its fields, the attachment
    /// types and the kind of each value, never a value itself.
    /// </summary>
    public static string Shape(JsonElement payload)
    {
        var root = Body(payload);
        if (root.ValueKind != JsonValueKind.Object) return "no message object";
        if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
        {
            if (Text(root, "direction") is null) return "no message object";
            message = root;
        }

        var fields = message.EnumerateObject().Select(p => $"{p.Name}:{p.Value.ValueKind.ToString().ToLowerInvariant()}");
        var attachments = message.TryGetProperty("attachments", out var list) && list.ValueKind == JsonValueKind.Array
            ? string.Join(",", list.EnumerateArray().Select(a => a.ValueKind == JsonValueKind.Object ? Text(a, "type") ?? "?" : "?"))
            : "-";
        // Record field names, not their values, so a provider callback missing an action ID can be diagnosed.
        var envelope = payload.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object ? data : root;
        static string MetadataShape(JsonElement node) => node.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object
            ? string.Join(",", metadata.EnumerateObject().Select(p => p.Name)) : "-";
        var shape = $"metadata:{MetadataShape(envelope)} message.metadata:{MetadataShape(message)} | {string.Join(" ", fields)} | attachments: {attachments}";
        return shape.Length <= 300 ? shape : shape[..300];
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
        account.LastPayloadShape = ZernioPayload.Shape(doc.RootElement);
        // What became of the message, for the admin's panel; saved with the account's last-message time.
        account.LastWebhookResult = outcome == "stored" && message.Type != "audio" && string.IsNullOrEmpty(message.Text) ? "stored_unsupported" : outcome;
        await assistant.SaveChangesAsync(cancellationToken);
    }
}
