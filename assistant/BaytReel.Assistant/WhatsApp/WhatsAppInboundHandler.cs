using System.Text.Json;
using BaytReel.Assistant.Data;
using BaytReel.Assistant.Leads;
using BaytReel.Assistant.Settings;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Speech;
using BaytReel.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BaytReel.Assistant.WhatsApp;

/// <summary>A payload Meta sent to the agency's webhook, filed in storage.</summary>
public sealed record WhatsAppInbound(string StorageKey);

/// <summary>
/// Turns what Meta delivered into leads and messages (job <c>assistant.whatsapp_inbound</c>): a new number becomes a lead,
/// a known one continues its conversation, and a message starts the automatic search unless a person has taken over or the
/// lead opted out. It only reacts to messages the lead sent; it never starts a conversation. Safe to run twice: a message
/// id is stored once.
/// </summary>
public sealed class WhatsAppInboundHandler(
    AssistantDbContext assistant,
    CoreDbContext core,
    IObjectStorage storage,
    IJobQueue jobs,
    AutoReplies autoReplies,
    IMessagingChannel channel,
    ISpeechTranscriber speech,
    TimeProvider time,
    ILogger<WhatsAppInboundHandler> logger) : IJobHandler<WhatsAppInbound>
{
    public const string JobType = "assistant.whatsapp_inbound";

    private static readonly string[] OptOutWords = ["stop", "unsubscribe", "cancel", "ايقاف", "إيقاف", "الغاء", "إلغاء", "توقف"];

    private static readonly string[] OptInWords = ["start", "ابدأ", "بدء", "ابدا"];

    public async Task HandleAsync(WhatsAppInbound payload, JobContext context, CancellationToken cancellationToken)
    {
        var account = await assistant.WhatsAppAccounts.SingleOrDefaultAsync(cancellationToken);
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
        var index = 0;
        foreach (var value in Values(doc.RootElement))
        {
            if (value.TryGetProperty("metadata", out var meta)
                && meta.TryGetProperty("phone_number_id", out var pid)
                && pid.GetString() != account.PhoneNumberId)
            {
                continue;
            }

            if (!value.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var message in messages.EnumerateArray())
            {
                await HandleMessageAsync(account, value, message, index++, cancellationToken);
            }
        }
    }

    public const string AgentStoppedText = "Done, you won't get lead alerts from BaytReel any more. Send START any time to get them again.";

    public const string AgentStartedText = "Lead alerts from BaytReel are back on.";

    /// <summary>
    /// A message from an agent's (or the office alert) number is not a lead: it never creates one. STOP turns their alerts off and
    /// START back on, each confirmed with one line (they just wrote, so the window is open). Returns true when the sender is one.
    /// </summary>
    private async Task<bool> HandleAgentMessageAsync(string phone, string? text, CancellationToken cancellationToken)
    {
        var profile = await core.AgencyProfiles.SingleOrDefaultAsync(cancellationToken);
        if (profile is null)
        {
            return false;
        }

        var agents = profile.Agents().ToList();
        var agentIndex = agents.FindIndex(a => a.Phone == phone);
        var isOffice = profile.AlertPhone == phone;
        if (agentIndex < 0 && !isOffice)
        {
            return false;
        }

        var word = text?.Trim().ToLowerInvariant();
        bool? optOut = word is null ? null : OptOutWords.Contains(word) ? true : OptInWords.Contains(word) ? false : null;
        if (optOut is not { } stop)
        {
            return true;
        }

        if (agentIndex >= 0)
        {
            agents[agentIndex] = agents[agentIndex] with { OptedOut = stop };
            profile.SetAgents(agents);
        }

        if (isOffice)
        {
            profile.AlertPhoneOptedOut = stop;
        }

        profile.UpdatedAt = time.GetUtcNow();
        await core.SaveChangesAsync(cancellationToken);
        try
        {
            await channel.SendTextAsync(phone, stop ? AgentStoppedText : AgentStartedText, cancellationToken);
        }
        catch (ChannelSendException)
        {
            // The choice is saved; the confirmation is a courtesy.
        }

        return true;
    }

    private static IEnumerable<JsonElement> Values(JsonElement root)
    {
        if (!root.TryGetProperty("entry", out var entries) || entries.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var entry in entries.EnumerateArray())
        {
            if (!entry.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var change in changes.EnumerateArray())
            {
                if (change.TryGetProperty("value", out var value))
                {
                    yield return value;
                }
            }
        }
    }

    private async Task HandleMessageAsync(WhatsAppAccount account, JsonElement value, JsonElement message, int index, CancellationToken cancellationToken)
    {
        var id = message.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
        var from = message.TryGetProperty("from", out var fromElement) ? fromElement.GetString() : null;
        var type = message.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;
        string? text = null;
        if (type == "text" && message.TryGetProperty("text", out var textElement) && textElement.TryGetProperty("body", out var body))
        {
            text = body.GetString()?.Trim();
        }

        string? cardActionId = null;
        if (type is "interactive" or "button")
        {
            // Media carousel and template quick replies can arrive as type=button with button.payload.
            // Ordinary interactive replies carry interactive.*_reply.id instead.
            cardActionId = CarouselActions.CallbackId(message);
            var title = CarouselActions.CallbackTitle(message);
            if (CarouselActions.TryParse(cardActionId, out var visit, out _))
            {
                type = "text";
                text = title ?? CarouselActions.Label(ReplyLocale.English, visit);
            }
            else if (CarouselActions.TryParseTitle(title, out _))
            {
                type = "text";
                text = title;
            }
        }

        string? audioRef = null;
        if (type == "audio")
        {
            audioRef = message.TryGetProperty("audio", out var audio) && audio.TryGetProperty("id", out var audioId) ? audioId.GetString() : null;
        }

        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(from))
        {
            return;
        }

        await ProcessAsync(new InboundMessage(id, from, type, text, audioRef, CardActionId: cardActionId, ProfileName: ContactName(value, from)), index, now => account.LastInboundAt = now, cancellationToken);
    }

    // A webhook can batch contacts: only use the profile belonging to this sender, never the first contact blindly.
    private static string? ContactName(JsonElement value, string from)
    {
        if (!value.TryGetProperty("contacts", out var contacts) || contacts.ValueKind != JsonValueKind.Array) return null;
        foreach (var contact in contacts.EnumerateArray())
        {
            if (contact.ValueKind == JsonValueKind.Object
                && contact.TryGetProperty("wa_id", out var waId) && waId.ValueKind == JsonValueKind.String
                && waId.GetString()?.TrimStart('+') == from.TrimStart('+')
                && contact.TryGetProperty("profile", out var profile) && profile.ValueKind == JsonValueKind.Object
                && profile.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                return name.GetString();
        }
        return null;
    }

    /// <summary>
    /// What every provider reduces a lead's message to before it becomes a lead message.
    /// </summary>
    /// <param name="Id">The provider's id for the message; stored once, so a repeated delivery is ignored.</param>
    /// <param name="From">The lead's phone number, digits with or without a leading +.</param>
    /// <param name="Type"><c>text</c>, <c>audio</c> (a voice note) or anything else (a picture, a location...).</param>
    /// <param name="AudioRef">What the channel needs to download the voice note (<see cref="IMessagingChannel.DownloadMediaAsync"/>).</param>
    public sealed record InboundMessage(string Id, string From, string? Type, string? Text, string? AudioRef, string? ProviderConversationId = null, string? CardActionId = null, string? ProfileName = null);

    /// <summary>Makes or continues the lead for one message the lead sent and starts what follows. Shared by every provider.</summary>
    /// <param name="markInbound">Told when the message was stored, so the provider's account row shows the last message.</param>
    /// <returns>What happened, for the admin's diagnostics: <c>stored</c>, <c>duplicate</c>, <c>invalid_number</c> or <c>agent_number</c> (the sender is one of the agency's own agent or alert numbers, which never become leads).</returns>
    public async Task<string> ProcessAsync(InboundMessage inbound, int index, Action<DateTimeOffset> markInbound, CancellationToken cancellationToken)
    {
        var id = inbound.Id;
        var type = inbound.Type;
        var text = inbound.Text;
        if (await assistant.LeadMessages.AnyAsync(m => m.ExternalId == id, cancellationToken))
        {
            return "duplicate";
        }

        var digits = new string(inbound.From.Where(char.IsDigit).ToArray());
        if (!PhoneNumberNormalizer.TryNormalize("+" + digits, "LB", out var phone))
        {
            logger.LogWarning("Ignored a WhatsApp message from a number that is not valid");
            return "invalid_number";
        }

        if (await HandleAgentMessageAsync(phone, type == "text" ? text : null, cancellationToken))
        {
            logger.LogInformation("WhatsApp message from one of the agency's agent or alert numbers: not a lead");
            return "agent_number";
        }

        // A voice note is read like text: the audio is fetched, turned into words and dropped; only the words are kept.
        var transcribed = false;
        var voiceFailed = false;
        if (type == "audio")
        {
            if (string.IsNullOrWhiteSpace(inbound.AudioRef))
                logger.LogWarning("WhatsApp voice note has no media reference");
            text = string.IsNullOrWhiteSpace(inbound.AudioRef) ? null : await TranscribeAsync(inbound.AudioRef, cancellationToken);
            transcribed = text is not null;
            voiceFailed = text is null;
        }

        // Serialize the short database write per agency: otherwise two simultaneous messages can both
        // create a lead, allocate the same running number, or overwrite a session reset. Transcription
        // happens before this lock; it is never held while waiting on the speech or AI provider.
        await assistant.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await assistant.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_lock(hashtextextended('assistant.inbound:' || current_setting('app.agency_id'), 0))", cancellationToken);
            try
            {
                return await StoreMessageAsync(id, phone, text, transcribed, voiceFailed, index, markInbound, inbound.ProviderConversationId, inbound.CardActionId, inbound.ProfileName, cancellationToken);
            }
            finally
            {
                await assistant.Database.ExecuteSqlRawAsync(
                    "SELECT pg_advisory_unlock(hashtextextended('assistant.inbound:' || current_setting('app.agency_id'), 0))", CancellationToken.None);
            }
        }
        finally
        {
            await assistant.Database.CloseConnectionAsync();
        }
    }

    private async Task<string> StoreMessageAsync(string id, string phone, string? text, bool transcribed, bool voiceFailed, int index,
        Action<DateTimeOffset> markInbound, string? providerConversationId, string? cardActionId, string? profileName, CancellationToken cancellationToken)
    {
        // Another delivery may have written it while this job was transcribing or waiting for the lock.
        if (await assistant.LeadMessages.AnyAsync(m => m.ExternalId == id, cancellationToken))
        {
            return "duplicate";
        }

        var now = time.GetUtcNow().AddTicks(index);
        var newSession = false;
        var lead = await assistant.Leads.Where(l => l.Phone == phone && l.Channel == LeadChannel.Whatsapp)
            .OrderByDescending(l => l.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        if (lead is null || lead.Status == LeadStatus.Closed)
        {
            // A closed lead is finished (the deal is done or lost): the same number writing again is a new request, so it
            // gets a new lead with a clean search. The old lead and its history stay as they were, for staff. Only the
            // lead's opt-out carries over: a person who asked us to stop is not messaged again because a lead was closed.
            var previous = lead;
            newSession = previous is not null;
            lead = new Lead
            {
                Id = Guid.CreateVersion7(now),
                Phone = phone,
                Channel = LeadChannel.Whatsapp,
                Status = LeadStatus.New,
                Name = previous?.Name,
                Number = await assistant.Leads.MaxAsync(l => (int?)l.Number, cancellationToken) is { } last ? last + 1 : 1,
                PreviousLeadId = previous?.Id,
                OptedOut = previous?.OptedOut ?? false,
                CreatedAt = now,
                UpdatedAt = now,
                LastActivityAt = now,
            };
            assistant.Leads.Add(lead);
        }
        else if (now - lead.LastActivityAt > FindMatchesHandler.ConversationWindow)
        {
            // A long silence on a lead that is still open: it is the same lead for staff (owner, notes, any hand-over stay),
            // but what the lead asked for before no longer counts. The next message starts a fresh search.
            newSession = true;
            lead.WantsJson = null;
            lead.DraftText = null;
            lead.DraftError = null;
            lead.SearchState = LeadSearchState.None;
            lead.SearchError = null;
            var stale = await assistant.LeadMatches.Where(m => m.LeadId == lead.Id).ToListAsync(cancellationToken);
            assistant.LeadMatches.RemoveRange(stale);
        }

        // Backfill missing names for existing leads too; never replace a name entered/corrected by agency staff.
        if (string.IsNullOrWhiteSpace(lead.Name))
            lead.Name = CustomerGreeting.ProfileName(profileName);

        CarouselSelection? selection = null;
        var hasAction = CarouselActions.TryParse(cardActionId, out var visit, out var token);
        var titleVisit = false;
        var hasTitle = !hasAction && CarouselActions.TryParseTitle(text, out titleVisit);
        if (hasAction || hasTitle)
        {
            if (!hasAction) visit = titleVisit;
            var candidates = await assistant.LeadMessages.AsNoTracking().Where(m => m.LeadId == lead.Id
                && m.Side == MessageSide.Team && m.Automated && m.ExternalId != null && m.ExternalId.StartsWith("carousel:")
                && m.ButtonUrl != null).ToListAsync(cancellationToken);
            var matching = hasAction
                ? candidates.Where(c => CarouselActions.Token(c.Id).Equals(token, StringComparison.OrdinalIgnoreCase)).ToArray()
                : candidates.Where(c => CarouselActions.Title(c.Id, CarouselActions.Reference(c.Text), CarouselActions.Locale(c.ButtonLabel), visit)
                    .Equals(text?.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
            // The same property may have been shown more than once. A visible REF can match those copies, but never
            // different source URLs (or different REFs). A duplicated opaque token is always treated as ambiguous.
            var card = matching.Length == 1 ? matching[0]
                : !hasAction && matching.Length > 1 && matching.Select(c => (c.ButtonUrl, Reference: CarouselActions.Reference(c.Text))).Distinct().Count() == 1
                    ? matching.OrderByDescending(c => c.CreatedAt).First() : null;
            if (card is null)
                logger.LogWarning("WhatsApp carousel action did not resolve to one delivered property (payload={HasPayload}, title={HasTitle}, matches={Matches})", hasAction, hasTitle, matching.Length);
            selection = new CarouselSelection(card?.Id, visit);
            var locale = card is not null ? CarouselActions.Locale(card.ButtonLabel) : ReplyLanguage.From(ConversationContext.StoredLanguage(lead.WantsJson));
            var reference = card is null ? null : CarouselActions.Reference(card.Text);
            // Store readable intent + REF for the agency inbox and for any messages arriving while the job is pending.
            text = CarouselActions.Label(locale, visit) + (reference is null ? "" : $" (REF {reference})");
        }

        var stored = new LeadMessage
        {
            Id = Guid.CreateVersion7(now),
            LeadId = lead.Id,
            Side = MessageSide.Lead,
            Text = string.IsNullOrEmpty(text) ? (voiceFailed ? "[voice note could not be transcribed]" : "[unsupported message]") : Truncate(text),
            Transcribed = transcribed,
            NewSession = newSession,
            ExternalId = id,
            CreatedAt = now,
        };
        assistant.LeadMessages.Add(stored);
        lead.LastActivityAt = now;
        lead.UpdatedAt = now;
        markInbound(now);

        LeadMessage? reply = null;
        var search = false;
        var lowered = text?.Trim().ToLowerInvariant();
        if (lowered is not null && OptOutWords.Contains(lowered))
        {
            lead.OptedOut = true;
            lead.AutoReplyPending = false;
        }
        else if (lowered is not null && OptInWords.Contains(lowered) && lead.OptedOut)
        {
            lead.OptedOut = false;
        }
        else if (AutoReplies.StaffTookOver(lead))
        {
            lead.Status = LeadStatus.Waiting;
        }
        else if (voiceFailed)
        {
            // Not a hand-over: ask for text, once per voice note, and leave the lead for staff to see.
            lead.Status = LeadStatus.Waiting;
            if (AutoReplies.MayAnswer(lead))
            {
                var language = ConversationContext.StoredLanguage(lead.WantsJson);
                var textReply = language is null ? AutoReplies.VoiceFailed : ReplyLanguage.From(language).Pick(
                    "Sorry, I couldn't hear that voice note properly. Could you type it for me?",
                    "سامحني، ما قدرت أسمع الرسالة الصوتية منيح. فيك تكتبها لي؟",
                    "Ma 2dert esma3 el voice note mnih. Fik tektobli yeh?");
                reply = autoReplies.AddList(lead, textReply);
            }
        }
        else if (string.IsNullOrEmpty(text))
        {
            reply = await autoReplies.HandOffAsync(lead, null, null, null, cancellationToken, "unsupported_message");
        }
        else if (!lead.OptedOut)
        {
            lead.SearchState = LeadSearchState.Searching;
            lead.SearchError = null;
            lead.AutoReplyPending = true;
            search = true;
        }

        try
        {
            await assistant.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            assistant.ChangeTracker.Clear();
            if (await assistant.LeadMessages.AnyAsync(m => m.ExternalId == id, cancellationToken))
            {
                return "duplicate";
            }

            throw;
        }

        if (search)
        {
            await jobs.EnqueueAsync(
                new FindMatches(lead.Id, stored.Id, providerConversationId, selection, ShowTyping: true),
                new EnqueueOptions { IdempotencyKey = $"assistant-find:{stored.Id:N}:wa", Priority = JobPriority.Interactive },
                cancellationToken);
        }

        if (reply is not null)
        {
            await autoReplies.EnqueueSendAsync(reply, cancellationToken);
        }

        return "stored";
    }

    /// <summary>Largest voice note taken, in bytes (a few minutes of a WhatsApp voice note).</summary>
    private const int VoiceNoteMaxBytes = 1_000_000;

    /// <summary>The words of a voice note, or null when it could not be fetched or read (or says nothing).</summary>
    private async Task<string?> TranscribeAsync(string mediaId, CancellationToken cancellationToken)
    {
        try
        {
            var media = await channel.DownloadMediaAsync(mediaId, VoiceNoteMaxBytes, cancellationToken);
            if (media is null)
            {
                logger.LogWarning("WhatsApp voice note media is unavailable or invalid");
                return null;
            }

            using var audio = new MemoryStream(media.Bytes);
            var words = (await speech.TranscribeAsync(audio, media.ContentType, cancellationToken)).Trim();
            if (words.Count(char.IsLetter) >= 2) return words;
            logger.LogWarning("WhatsApp voice note returned an empty or unusable transcript");
            return null;
        }
        catch (Exception e) when (e is SpeechUnavailableException or ChannelSendException)
        {
            logger.LogWarning("A voice note could not be transcribed ({Reason})", e is SpeechUnavailableException s ? s.Code : "channel");
            return null;
        }
    }

    private static string Truncate(string text) =>
        text.Length <= LeadMessageConfiguration.TextMaxLength ? text : text[..LeadMessageConfiguration.TextMaxLength];
}
