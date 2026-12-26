namespace BaytReel.Assistant.WhatsApp;

/// <summary>Meta's native interactive media-carousel payload, also accepted by Zernio's interactive API.</summary>
public static class CarouselPayload
{
    public static object Build(string body, IReadOnlyList<CarouselCard> cards)
    {
        if (body.Length is < 1 or > 1024 || cards.Count is < 2 or > 10
            || cards.Any(c => !IsEligible(c))
            || cards.Select(c => c.ReplyButtons?.Count ?? 0).Distinct().Count() != 1)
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
                    action = c.ReplyButtons is { Count: > 0 } buttons
                        ? (object)new { buttons = buttons.Select(b => new { type = "quick_reply", quick_reply = new { id = b.Id, title = b.Title } }).ToArray() }
                        : new { name = "cta_url", parameters = new { display_text = c.ButtonLabel, url = c.ButtonUrl } },
                }).ToArray(),
            },
        };
    }

    public static object BuildVisitPicker(string body, string button, IReadOnlyList<CarouselVisitOption> choices)
    {
        if (body.Length is < 1 or > 1024 || button.Length is < 1 or > 20 || choices.Count is < 1 or > 10
            || choices.Any(c => c.Id.Length is < 1 or > 200 || c.Title.Length is < 1 or > 24 || c.Description.Length > 72))
            throw new ChannelSendException("picker_invalid", false, "The selection list cannot be sent.");
        return new
        {
            type = "list",
            body = new { text = body },
            action = new { button, sections = new[] { new { rows = choices.Select(c => new { id = c.Id, title = c.Title, description = c.Description }).ToArray() } } },
        };
    }

    public static bool IsEligible(CarouselCard card) =>
        card.Body.Length is > 0 and <= 160 && card.ButtonLabel.Length is > 0 and <= 20
        && WebLink(card.ImageUrl) && WebLink(card.ButtonUrl)
        && (card.ReplyButtons is null || (card.ReplyButtons.Count is >= 1 and <= 3
            && card.ReplyButtons.All(b => b.Id.Length is > 0 and <= 20 && b.Title.Length is > 0 and <= 20)));

    private static bool WebLink(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http";
}
