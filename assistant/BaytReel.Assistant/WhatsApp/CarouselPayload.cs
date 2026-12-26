namespace BaytReel.Assistant.WhatsApp;

/// <summary>Meta's native interactive media-carousel payload, also accepted by Zernio's interactive API.</summary>
public static class CarouselPayload
{
    public static object Build(string body, IReadOnlyList<CarouselCard> cards)
    {
        if (body.Length is < 1 or > 1024 || cards.Count is < 2 or > 10
            || cards.Any(c => c.Body.Length is < 1 or > 160 || c.ButtonLabel.Length is < 1 or > 20
                || !WebLink(c.ImageUrl) || !WebLink(c.ButtonUrl)))
            throw new ChannelSendException("carousel_invalid", false, "The cards cannot be sent as a media carousel.");

        return new
        {
            type = "carousel",
            body = new { text = body },
            action = new
            {
                cards = cards.Select((c, index) => new
                {
                    card_index = index,
                    type = "cta_url",
                    header = new { type = "image", image = new { link = c.ImageUrl } },
                    body = new { text = c.Body },
                    action = new { name = "cta_url", parameters = new { display_text = c.ButtonLabel, url = c.ButtonUrl } },
                }).ToArray(),
            },
        };
    }

    private static bool WebLink(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http";
}
