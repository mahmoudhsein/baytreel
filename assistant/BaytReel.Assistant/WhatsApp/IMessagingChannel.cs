namespace BaytReel.Assistant.WhatsApp;

/// <summary>A file a lead sent: its bytes (held in memory only) and type.</summary>
public sealed record InboundMedia(byte[] Bytes, string ContentType);

public sealed record CarouselReplyButton(string Id, string Title);
public sealed record CarouselVisitOption(string Id, string Title, string Description);

public sealed record CarouselCard(string ImageUrl, string Body, string ButtonLabel, string ButtonUrl, IReadOnlyList<CarouselReplyButton>? ReplyButtons = null);

/// <summary>A message could not be sent. <see cref="Transient"/> means trying again later may work.</summary>
public sealed class ChannelSendException(string code, bool transient, string message) : Exception(message)
{
    /// <summary>Why: "not_connected", "rejected", "unavailable"...</summary>
    public string Code { get; } = code;

    public bool Transient { get; } = transient;
}

/// <summary>
/// A way to reach leads (architecture §7.1). Everything above a channel (understanding, search, replies, hand-off)
/// speaks only to this; WhatsApp is the first implementation and nothing above it may assume WhatsApp.
/// </summary>
public interface IMessagingChannel
{
    /// <summary>Sends plain text to a lead for the current agency.</summary>
    /// <param name="to">The lead's phone number in E.164.</param>
    /// <returns>The channel's own id for the sent message.</returns>
    /// <exception cref="ChannelSendException">The message was not sent.</exception>
    Task<string> SendTextAsync(string to, string text, CancellationToken cancellationToken);

    /// <summary>Best-effort native typing indicator in response to an inbound message, never a chat message.</summary>
    Task SendTypingAsync(string inboundMessageId, string? providerConversationId, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Downloads a file the lead sent (a voice note) by the channel's id for it; null when it is gone or larger than <paramref name="maxBytes"/>.</summary>
    Task<InboundMedia?> DownloadMediaAsync(string mediaId, int maxBytes, CancellationToken cancellationToken);

    /// <summary>Sends a picture the channel fetches from a public link, with an optional caption.</summary>
    /// <exception cref="ChannelSendException">The message was not sent.</exception>
    /// <summary>
    /// Sends a card: an optional photo, a short body and one button that opens a link. A channel or app that can't show it
    /// throws <see cref="ChannelSendException"/> and the caller sends the same facts as plain text.
    /// </summary>
    Task<string> SendCardAsync(string to, string? imageUrl, string body, string buttonLabel, string buttonUrl, CancellationToken cancellationToken);

    /// <summary>One native horizontally scrollable media carousel. An unsupported channel throws a definite rejection.</summary>
    Task<string> SendCarouselAsync(string to, string body, IReadOnlyList<CarouselCard> cards, string idempotencyKey, CancellationToken cancellationToken) =>
        throw new ChannelSendException("carousel_unsupported", false, "Carousel is not supported by this channel.");

    /// <summary>Send a carousel within the provider's existing conversation when it requires conversation-based delivery.</summary>
    Task<string> SendCarouselInConversationAsync(string to, string body, IReadOnlyList<CarouselCard> cards, string idempotencyKey, string? providerConversationId, CancellationToken cancellationToken) =>
        SendCarouselAsync(to, body, cards, idempotencyKey, cancellationToken);

    /// <summary>Native list fallback when a provider only supports URL buttons on media carousels.</summary>
    Task<string> SendVisitPickerAsync(string to, string body, string button, IReadOnlyList<CarouselVisitOption> choices, CancellationToken cancellationToken) =>
        throw new ChannelSendException("picker_unsupported", false, "Visit selection list is not supported.");

    /// <summary>
    /// Sends an approved message template (the only kind of message allowed outside the 24-hour window, e.g. an alert to an agent who
    /// has not written lately). <paramref name="bodyParams"/> fill {{1}}, {{2}}... in order; each must be one line.
    /// </summary>
    /// <exception cref="ChannelSendException">The message was not sent.</exception>
    Task<string> SendTemplateAsync(string to, string templateName, string language, IReadOnlyList<string> bodyParams, CancellationToken cancellationToken);

    Task<string> SendImageAsync(string to, string imageUrl, string? caption, CancellationToken cancellationToken);
}
