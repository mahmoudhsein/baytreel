namespace BaytReel.Assistant.WhatsApp;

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

    /// <summary>Sends a picture the channel fetches from a public link, with an optional caption.</summary>
    /// <exception cref="ChannelSendException">The message was not sent.</exception>
    /// <summary>
    /// Sends a card: an optional photo, a short body and one button that opens a link. A channel or app that can't show it
    /// throws <see cref="ChannelSendException"/> and the caller sends the same facts as plain text.
    /// </summary>
    Task<string> SendCardAsync(string to, string? imageUrl, string body, string buttonLabel, string buttonUrl, CancellationToken cancellationToken);

    Task<string> SendImageAsync(string to, string imageUrl, string? caption, CancellationToken cancellationToken);
}
