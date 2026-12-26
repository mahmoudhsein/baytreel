using BaytReel.Assistant.Data;
using BaytReel.Assistant.Settings;
using BaytReel.Assistant.WhatsApp;
using BaytReel.Core.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;

namespace BaytReel.Assistant.Leads;

public sealed record SendWhatsAppMessage(Guid MessageId, Guid[]? CarouselCardIds = null, string? ProviderConversationId = null);

/// <summary>
/// What BaytReel says to a WhatsApp lead on its own (docs/assistant-plan.md, step 6): the matching list, and a short
/// notice when a person takes over. It only ever answers a lead who wrote first, never to someone who opted out or
/// after a person took the conversation, and never discusses price or promises anything.
/// </summary>
public sealed class AutoReplies(AssistantDbContext assistant, LeadRouter router, IJobQueue jobs, TimeProvider time)
{
    // No notice goes to a lead just because staff are needed: the lead is flagged for the REF agent (or the shared list) and
    // the chat carries on. Only when the lead asked for something directly (a visit, a person, a price talk) is there one
    // short, natural line, once, so they are not left in silence.
    // The visit line never names a listing and never asks for a day or time: it only promises a follow-up, in the lead's
    // own script (Latin letters for Arabizi, Arabic letters for Arabic).
    public const string VisitEn = "Of course! Someone from the agency will follow up with you shortly.";

    public const string VisitAr = "أكيد! رح يتواصل معك حدا من الوكالة بأقرب وقت.";

    public const string VisitArabizi = "Akid, tekram! Fi 7ada mn el agency rah yet2akad ma3ak ba2reb wa2et.";

    public const string PersonEn = "Sure, someone will reach out to you.";

    public const string PersonAr = "تكرم، رح يحكيك حدا.";

    public const string PersonArabizi = "Tekram, fi 7ada rah ykellmak.";

    public const string FreshStartEn = "Welcome back! Let's start a new search.";

    public const string FreshStartAr = "أهلًا فيك من جديد! خلينا نبلش بحث جديد.";

    public const string FreshStartArabizi = "Ahla w sahla min jdid! Khallina nballesh ba7es jdid.";

    public const string ClosingArabizi = "Fina kamen nkammel el ba7es w nrattib ziyara aw telephone bi ayya wa2et byenesbak.";

    public const string ClosingEn = "The team can also keep looking and arrange a visit or a call whenever suits you.";

    public const string ClosingAr = "وفينا كمان نكمّل البحث ونرتّب زيارة أو مكالمة بأي وقت بيناسبك.";

    /// <summary>
    /// The one closing line of a lead's conversation: sent when the lead wraps up (thanks, an acknowledgement) after being shown
    /// listings, and never again. Null when it was already sent. The caller saves, then sends it.
    /// </summary>
    public LeadMessage? AddClosing(Lead lead, bool arabic) => AddClosing(lead, arabic ? ReplyLocale.Arabic : ReplyLocale.English);

    public LeadMessage? AddClosing(Lead lead, ReplyLocale locale)
    {
        if (lead.ClosingSent)
        {
            return null;
        }

        lead.ClosingSent = true;
        return Add(lead, locale.Pick(ClosingEn, ClosingAr, ClosingArabizi));
    }

    /// <summary>Whether BaytReel may write to this lead on its own at all.</summary>
    public static bool MayAnswer(Lead lead) =>
        lead.Channel == LeadChannel.Whatsapp && lead.Phone is not null && !lead.OptedOut && !StaffTookOver(lead);

    /// <summary>A person replied on this chat (or an older hand-over with no recorded reason): the Assistant stays silent.</summary>
    public static bool StaffTookOver(Lead lead) => lead.HandedOff && lead.HandOffReason is null or "staff";

    /// <summary>Adds the list as a message from BaytReel; the caller saves, then calls <see cref="EnqueueSendAsync"/>.</summary>
    public LeadMessage AddList(Lead lead, string text) => Add(lead, text);

    /// <summary>
    /// A person is needed: the lead is flagged for follow-up and given an owner by the agency's rules (the agent whose code is
    /// in the REF, else the shared list). The lead is told nothing, except one short line, once, when they asked for a visit,
    /// a person or a price talk directly (the agency's own wording from Settings when it has set one). Returns that line, or
    /// null. The caller saves, then calls <see cref="EnqueueSendAsync"/>.
    /// </summary>
    public async Task<LeadMessage?> HandOffAsync(
        Lead lead, LeadWants? wants, string? requestText, string? shownRef, CancellationToken cancellationToken, string reason = "other", ReplyLocale? replyLocale = null)
    {
        var alreadyHandedOff = lead.HandedOff;
        lead.HandedOff = true;
        lead.HandOffReason = reason;
        lead.Status = LeadStatus.Waiting;
        lead.OwnerUserId ??= await router.OwnerForAsync(wants, requestText, shownRef, cancellationToken);
        if (!alreadyHandedOff && reason is not ("unsupported_message" or "staff"))
        {
            // The agent on the REF is told on their own phone (agents don't sign in). The job runs after the caller has saved the lead.
            var (code, reference) = await router.AgentForAsync(requestText, shownRef, cancellationToken);
            await jobs.EnqueueAsync(
                new AgentAlert(lead.Id, reason, code, reference, AgentAlertHandler.Describe(wants)),
                new EnqueueOptions { IdempotencyKey = $"assistant-agent-alert:{lead.Id:N}", Priority = JobPriority.Interactive },
                cancellationToken);
        }

        if (lead.OptedOut || lead.Channel != LeadChannel.Whatsapp || lead.Phone is null)
        {
            return null;
        }

        // The notice is said once: a lead already handed over is not told again, and everything else keeps being answered.
        if (alreadyHandedOff)
        {
            return null;
        }

        var locale = replyLocale ?? ReplyLanguage.Resolve(null, requestText ?? "", null);
        if (reason is not ("visit" or "person" or "negotiation"))
        {
            return null;
        }

        // Arabic spoken but typed in Latin letters (Arabizi) is answered in Latin letters, not Arabic script.
        var text = reason == "visit"
            ? locale.Pick(VisitEn, VisitAr, VisitArabizi)
            : locale.Pick(PersonEn, PersonAr, PersonArabizi);
        return Add(lead, text);
    }

    public Task EnqueueSendAsync(LeadMessage message, CancellationToken cancellationToken) =>
        jobs.EnqueueAsync(
            new SendWhatsAppMessage(message.Id),
            new EnqueueOptions { IdempotencyKey = $"assistant-wa-send:{message.Id:N}", Priority = JobPriority.Interactive },
            cancellationToken);

    /// <summary>Send the lead-in and eligible listing cards together as one native carousel.</summary>
    public Task EnqueueCarouselAsync(LeadMessage leadIn, IReadOnlyList<LeadMessage> cards, CancellationToken cancellationToken, string? providerConversationId = null) =>
        jobs.EnqueueAsync(new SendWhatsAppMessage(leadIn.Id, cards.Select(c => c.Id).ToArray(), providerConversationId),
            new EnqueueOptions { IdempotencyKey = $"assistant-wa-send:{leadIn.Id:N}", Priority = JobPriority.Interactive }, cancellationToken);

    /// <summary>True when most of the letters are Arabic.</summary>
    public static bool IsArabic(string? text)
    {
        var letters = (text ?? string.Empty).Where(char.IsLetter).ToList();
        return letters.Count > 0 && letters.Count(c => c is >= '؀' and <= 'ۿ') * 2 >= letters.Count;
    }

    /// <summary>When a voice note can't be read: asked for as text, in both languages since there are no words to judge by.</summary>
    public const string VoiceFailed =
        "Sorry, I couldn't hear that voice note properly. Could you type it for me?\nسامحني، ما قدرت أسمع الرسالة الصوتية منيح. فيك تكتبها لي؟";

    public const string OptOutEn = "No problem, we won't message you again. If you change your mind, just send START.";

    public const string OptOutAr = "تكرم، ما رح نبعتلك رسائل بعد اليوم. وإذا غيّرت رأيك ابعت لنا \"ابدأ\".";

    /// <summary>The lead asked to stop: one confirmation, then nothing automatic. The caller saves, then sends it.</summary>
    public LeadMessage? OptOut(Lead lead, bool arabic) => OptOut(lead, arabic ? ReplyLocale.Arabic : ReplyLocale.English);

    public LeadMessage? OptOut(Lead lead, ReplyLocale locale)
    {
        var allowed = MayAnswer(lead);
        lead.OptedOut = true;
        lead.AutoReplyPending = false;
        lead.SearchState = LeadSearchState.None;
        if (!allowed)
        {
            return null;
        }

        var message = Add(lead, locale.Pick(OptOutEn, OptOutAr, "Tekram, ma rah neb3atlak messages ba3d el yom. Iza ghayyart rayak eb3at START."));
        message.ConfirmsOptOut = true;
        return message;
    }

    /// <summary>
    /// Adds one card per match, in order (photo, title, price, REF, and a button to the listing on the agency's website).
    /// Only a valid web link becomes a button; a match without one is sent as a photo with its facts, or as plain text.
    /// The caller saves, then sends each.
    /// </summary>
    public List<LeadMessage> AddCards(Lead lead, IReadOnlyList<BaytReel.Core.Search.PropertyMatch> matches, bool arabic) => AddCards(lead, matches, arabic ? ReplyLocale.Arabic : ReplyLocale.English);

    public List<LeadMessage> AddCards(Lead lead, IReadOnlyList<BaytReel.Core.Search.PropertyMatch> matches, ReplyLocale locale)
    {
        var cards = new List<LeadMessage>();
        var arabic = locale == ReplyLocale.Arabic;
        for (var i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            var price = m.PriceAmount is { } amount
                ? (arabic ? ReplyLanguage.Isolate($"${amount:N0}") : $"${amount:N0}") + (m.PricePeriod == BaytReel.Core.Listings.PricePeriod.Monthly ? locale.Pick(" per month", " شهريًا", " bel shaher") : string.Empty)
                : null;
            var facts = new List<string>();
            if (m.Bedrooms is { } beds)
            {
                facts.Add(locale.Pick(beds == 1 ? "1 bedroom" : $"{beds} bedrooms", $"غرف النوم: {ReplyLanguage.Isolate(beds.ToString())}", $"{beds} ghoraf nom"));
            }

            if (m.SizeSqm is > 0 and { } size)
            {
                facts.Add(arabic ? $"المساحة: {ReplyLanguage.Isolate(size + " m²")}" : $"{size} m²");
            }

            if (price is not null)
            {
                facts.Add(arabic ? $"السعر: {price}" : price);
            }

            var body = string.Join("\n", new[]
            {
                CardTitle(m, locale),
                string.Join(arabic ? "\n" : " · ", facts),
                arabic && !string.IsNullOrWhiteSpace(m.Location) ? $"المنطقة: {ReplyLanguage.Isolate(m.Location)}" : m.Location,
                string.IsNullOrWhiteSpace(m.Ref) ? null : (arabic ? ReplyLanguage.Isolate($"REF {m.Ref}") : $"REF {m.Ref}"),
            }.Where(x => !string.IsNullOrWhiteSpace(x)));
            var card = Add(lead, body, i + 1);
            card.MediaUrl = IsWebLink(m.PhotoUrl) ? m.PhotoUrl : null;
            if (IsWebLink(m.ListingUrl))
            {
                card.ButtonUrl = m.ListingUrl;
                card.ButtonLabel = locale.Pick("View listing", "عرض العقار", "Shuf l 3a2ar");
            }

            cards.Add(card);
        }

        return cards;
    }

    /// <summary>
    /// A short title from the listing's own fields ("Apartment for sale"), not the portal's long title with its REF and
    /// Arabic copy. Only a listing with no kind falls back to the first part of its title.
    /// </summary>
    public static string? CardTitle(BaytReel.Core.Search.PropertyMatch m, bool arabic) =>
        CardTitle(m, arabic ? ReplyLocale.Arabic : ReplyLocale.English);

    public static string? CardTitle(BaytReel.Core.Search.PropertyMatch m, ReplyLocale locale)
    {
        var category = m.Category?.Trim();
        if (locale != ReplyLocale.English)
        {
            var (ar, latin) = (category ?? "").ToLowerInvariant() switch
            {
                "apartment" or "flat" or "شقة" => ("شقة", "She2a"),
                "villa" or "فيلا" => ("فيلا", "Villa"),
                "land" or "أرض" => ("أرض", "Ard"),
                "house" or "منزل" => ("منزل", "Bayt"),
                "duplex" or "دوبلكس" => ("دوبلكس", "Duplex"),
                "chalet" or "شاليه" => ("شاليه", "Chalet"),
                "office" or "مكتب" => ("مكتب", "Maktab"),
                "shop" or "store" or "محل" => ("محل", "Ma7al"),
                "building" or "مبنى" => ("مبنى", "Mabna"),
                "warehouse" or "مستودع" => ("مستودع", "Mestawda3"),
                "studio" or "استوديو" => ("استوديو", "Studio"),
                "penthouse" => ("بنتهاوس", "Penthouse"),
                "townhouse" => ("تاون هاوس", "Townhouse"),
                _ => ("عقار", "3a2ar"),
            };
            category = locale == ReplyLocale.Arabic ? ar : latin;
        }
        if (!string.IsNullOrWhiteSpace(category))
        {
            var deal = m.DealType switch
            {
                "sale" => locale.Pick("for sale", "للبيع", "lal be3"),
                "rent" => locale.Pick("for rent", "للإيجار", "lal ajar"),
                _ => null,
            };
            return deal is null ? category : $"{category} {deal}";
        }

        if (string.IsNullOrWhiteSpace(m.Title)) return null;
        var first = m.Title.Split('/', 2)[0].Split(" - ", 2)[0].Trim();
        return first.Length > 60 ? first[..60].TrimEnd() + "…" : first;
    }

    private static bool IsWebLink(string? url) =>
        url is { Length: <= 1000 } && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    /// <summary>Adds a listing's details and then its photos, in order; the caller saves, then sends each.</summary>
    public List<LeadMessage> AddDetails(Lead lead, string text, IReadOnlyList<string> photoUrls, string? photoCaption)
    {
        var messages = new List<LeadMessage> { Add(lead, text, 0) };
        for (var i = 0; i < photoUrls.Count; i++)
        {
            var photo = Add(lead, i == 0 ? photoCaption ?? string.Empty : string.Empty, i + 1);
            photo.MediaUrl = photoUrls[i];
            messages.Add(photo);
        }

        return messages;
    }

    private LeadMessage Add(Lead lead, string text, int offset = 0)
    {
        var now = time.GetUtcNow().AddTicks(offset * 10_000); // whole milliseconds apart: the database keeps microseconds, and order matters
        var message = new LeadMessage { Id = Guid.CreateVersion7(now), LeadId = lead.Id, Side = MessageSide.Team, Text = text, Automated = true, CreatedAt = now };
        assistant.LeadMessages.Add(message);
        lead.LastActivityAt = now;
        lead.UpdatedAt = now;
        return message;
    }
}

/// <summary>Sends a message BaytReel or staff wrote to the lead's WhatsApp (job <c>assistant.send_whatsapp</c>); safe to run twice.</summary>
public sealed class SendWhatsAppHandler(
    AssistantDbContext assistant, BaytReel.Core.Data.CoreDbContext core, IMessagingChannel channel, IOptions<WhatsAppOptions> options, TimeProvider time, ILogger<SendWhatsAppHandler>? logger = null)
    : IJobHandler<SendWhatsAppMessage>
{
    public const string JobType = "assistant.send_whatsapp";

    /// <summary>WhatsApp allows free-form text only this long after the lead's last message.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    /// <summary>The longest text that fits the first-message template's variable (the whole body is limited to 1,024 characters).</summary>
    public const int TemplateTextMaxLength = 600;

    /// <summary>
    /// When the lead last wrote to us on WhatsApp. What staff typed in as the lead's words (call notes, a pasted chat) has a
    /// team member as its author and does not open the window.
    /// </summary>
    public static Task<DateTimeOffset?> LastWrittenAsync(AssistantDbContext assistant, Guid leadId, CancellationToken cancellationToken) =>
        assistant.LeadMessages.Where(m => m.LeadId == leadId && m.Side == MessageSide.Lead && m.CreatedByUserId == null)
            .OrderByDescending(m => m.CreatedAt).Select(m => (DateTimeOffset?)m.CreatedAt).FirstOrDefaultAsync(cancellationToken);

    public async Task HandleAsync(SendWhatsAppMessage payload, JobContext context, CancellationToken cancellationToken)
    {
        if (payload.CarouselCardIds is { Length: > 1 } ids)
        {
            await SendCarouselAsync(payload.MessageId, ids, payload.ProviderConversationId, context, cancellationToken);
            return;
        }

        var message = await assistant.LeadMessages.SingleOrDefaultAsync(m => m.Id == payload.MessageId, cancellationToken);
        if (message is null || message.ExternalId is not null || message.SendError is not null)
        {
            return;
        }

        var lead = await assistant.Leads.SingleAsync(l => l.Id == message.LeadId, cancellationToken);
        var lastFromLead = await LastWrittenAsync(assistant, lead.Id, cancellationToken);
        if (lead.Phone is null || lead.Channel != LeadChannel.Whatsapp)
        {
            message.SendError = "not_whatsapp";
        }
        else if (lead.OptedOut && (message.Automated || message.IsTemplate) && !message.ConfirmsOptOut)
        {
            message.SendError = "opted_out";
        }
        else if (message.IsTemplate)
        {
            // The lead has not written lately, so only the approved template may go out: greeting and sign-off are fixed in it,
            // and the staff's text fills one variable (a single line; Meta allows no line breaks in a variable).
            var agency = await core.Agencies.Select(a => a.Name).FirstOrDefaultAsync(cancellationToken);
            var arabic = AutoReplies.IsArabic(message.Text);
            var first = (lead.Name ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            try
            {
                message.ExternalId = await channel.SendTemplateAsync(
                    lead.Phone,
                    options.Value.FirstMessageTemplate,
                    arabic ? "ar" : "en",
                    [
                        AgentAlertHandler.One(first ?? (arabic ? "عزيزي العميل" : "there"), 40),
                        AgentAlertHandler.One(string.IsNullOrWhiteSpace(agency) ? "our team" : agency!, 60),
                        AgentAlertHandler.One(message.Text, TemplateTextMaxLength),
                    ],
                    cancellationToken);
            }
            catch (ChannelSendException e) when (!e.Transient || context.Attempt >= context.MaxAttempts)
            {
                message.SendError = e.Code;
            }
        }
        else if (lastFromLead is not { } last || time.GetUtcNow() - last > Window)
        {
            message.SendError = "window_closed";
        }
        else
        {
            try
            {
                message.ExternalId = message.ButtonUrl is not null
                    ? await SendCardAsync(lead.Phone, message, cancellationToken)
                    : message.MediaUrl is null
                        ? await channel.SendTextAsync(lead.Phone, message.Text, cancellationToken)
                        : await channel.SendImageAsync(lead.Phone, message.MediaUrl, string.IsNullOrWhiteSpace(message.Text) ? null : message.Text, cancellationToken);
            }
            catch (ChannelSendException e) when (!e.Transient || context.Attempt >= context.MaxAttempts)
            {
                message.SendError = e.Code;
            }
        }

        await assistant.SaveChangesAsync(cancellationToken);
    }

    private async Task SendCarouselAsync(Guid headId, Guid[] ids, string? providerConversationId, JobContext context, CancellationToken cancellationToken)
    {
        var head = await assistant.LeadMessages.SingleOrDefaultAsync(m => m.Id == headId, cancellationToken);
        if (head is null) return;
        var cards = await assistant.LeadMessages.Where(m => ids.Contains(m.Id) && m.LeadId == head.LeadId).ToListAsync(cancellationToken);
        if (cards.Count != ids.Length || cards.Any(c => !c.Automated || c.Side != MessageSide.Team) || !head.Automated) return;
        cards = ids.Select(id => cards.Single(c => c.Id == id)).ToList();
        var lead = await assistant.Leads.SingleAsync(l => l.Id == head.LeadId, cancellationToken);
        if (AutoReplies.StaffTookOver(lead)) return;

        var eligible = cards.Select(c => (Message: c, Card: new CarouselCard(c.MediaUrl ?? "", CarouselText(c.Text), c.ButtonLabel ?? "View", c.ButtonUrl ?? "")))
            .Where(c => CarouselPayload.IsEligible(c.Card)).Take(10).ToArray();
        var payload = eligible.Select(c => c.Card).ToArray();
        var last = await LastWrittenAsync(assistant, lead.Id, cancellationToken);
        if (AutoReplies.MayAnswer(lead) && last is not null && time.GetUtcNow() - last.Value <= Window
            && head.ExternalId is null && head.SendError is null && head.Text.Length is > 0 and <= 1024
            && cards.All(c => c.ExternalId is null && c.SendError is null)
            && payload.Length >= 2)
        {
            try
            {
                head.ExternalId = await channel.SendCarouselInConversationAsync(lead.Phone!, head.Text, payload, head.Id.ToString("N"), providerConversationId, cancellationToken);
                // One physical WhatsApp message; child rows retain their listing facts/REFs in the agency inbox.
                // Synthetic delivery markers are local only; never sent to the channel as message IDs.
                foreach (var (item, index) in eligible.Select((item, index) => (item, index)))
                    item.Message.ExternalId = $"carousel:{head.Id:N}:{index}";
                await assistant.SaveChangesAsync(cancellationToken);
                logger?.LogInformation("WhatsApp carousel sent for batch {BatchId}: {CardCount} of {TotalCount} cards", head.Id, payload.Length, cards.Count);
                // A missing image/link should not force all the other listings to stack vertically.
                foreach (var card in cards.Where(c => c.ExternalId is null))
                    await HandleAsync(new SendWhatsAppMessage(card.Id), context, cancellationToken);
                return;
            }
            catch (ChannelSendException e) when (e.Code == "carousel_delivery_unknown")
            {
                // The provider might already have accepted it. Do not duplicate the carousel or send all the cards again.
                logger?.LogWarning("WhatsApp carousel delivery unknown for batch {BatchId}", head.Id);
                head.SendError = e.Code;
                foreach (var card in cards) card.SendError = e.Code;
                await assistant.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (ChannelSendException e) when (!e.Transient)
            {
                logger?.LogWarning("WhatsApp carousel rejected for batch {BatchId}: {Code}; delivering individual cards", head.Id, e.Code);
            }
            catch (ChannelSendException e) when (e.Transient && context.Attempt >= context.MaxAttempts)
            {
                head.SendError = e.Code;
                foreach (var card in cards) card.SendError = e.Code;
                await assistant.SaveChangesAsync(cancellationToken);
                return;
            }
        }

        if (head.ExternalId is null && head.SendError is null && payload.Length < 2)
            logger?.LogWarning("WhatsApp carousel skipped for batch {BatchId}: only {EligibleCount} of {TotalCount} eligible cards", head.Id, payload.Length, cards.Count);

        // Also resumes safely after a partial fallback send. The regular handler skips sent rows.
        await HandleAsync(new SendWhatsAppMessage(headId), context, cancellationToken);
        foreach (var id in ids) await HandleAsync(new SendWhatsAppMessage(id), context, cancellationToken);
    }

    public static string CarouselText(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length <= 3) return string.Join("\n", lines);
        // The native card allows only two line breaks. Preserve the title, facts and location/REF without truncating.
        return string.Join("\n", lines[0], string.Join(" · ", lines.Skip(1).Take(lines.Length - 3)), string.Join(" · ", lines.TakeLast(2)));
    }

    /// <summary>A card that can't be shown (the lead's app or country doesn't support it) goes out as the same facts in plain text.</summary>
    private async Task<string> SendCardAsync(string to, LeadMessage message, CancellationToken cancellationToken)
    {
        try
        {
            return await channel.SendCardAsync(to, message.MediaUrl, message.Text, message.ButtonLabel ?? "View", message.ButtonUrl!, cancellationToken);
        }
        catch (ChannelSendException e) when (!e.Transient)
        {
            return await channel.SendTextAsync(to, $"{message.Text}\n{message.ButtonUrl}", cancellationToken);
        }
    }
}
