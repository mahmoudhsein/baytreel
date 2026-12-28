using System.Text.Json;
using BaytReel.Assistant.Data;
using BaytReel.Assistant.Settings;
using BaytReel.Assistant.WhatsApp;
using BaytReel.Core.Ai;
using BaytReel.Core.Common;
using BaytReel.Core.Jobs;
using BaytReel.Core.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BaytReel.Assistant.Leads;

public sealed record FindMatches(Guid LeadId, Guid MessageId, string? ProviderConversationId = null, CarouselSelection? CardSelection = null, bool ShowTyping = false);

/// <summary>
/// Reads what the lead asked for and finds the agency's listings that fit (job <c>assistant.find_matches</c>). The model
/// only turns words into criteria; the listings come from the deterministic search. A lead whose request can't be read is
/// marked failed so staff can try again; nothing is ever sent to the lead.
/// </summary>
public sealed class FindMatchesHandler(
    AssistantDbContext assistant,
    IAiService ai,
    IPropertySearchService search,
    BaytReel.Core.Data.CoreDbContext core,
    AutoReplies autoReplies,
    LeadRouter router,
    TimeProvider time,
    ILogger<FindMatchesHandler> logger,
    IMessagingChannel? channel = null)
    : IJobHandler<FindMatches>
{
    public const string JobType = "assistant.find_matches";

    /// <summary>Listings the reply and the WhatsApp cards use; staff can see up to <see cref="MatchesStored"/> on the lead page.</summary>
    public const int MatchesPerLead = 3;

    /// <summary>Every requirement-based match kept for the lead page's "See more listings".</summary>
    public const int MatchesStored = PropertySearchService.MaxTake;

    /// <summary>What a lead said earlier still counts for a new message sent within this long.</summary>
    public static readonly TimeSpan ConversationWindow = TimeSpan.FromHours(24);

    /// <summary>Photos sent with a listing's details.</summary>
    public const int MaxPhotos = 3;

    public async Task HandleAsync(FindMatches payload, JobContext context, CancellationToken cancellationToken)
    {
        // A job lease protects one job, not all jobs for a lead. A session lock serializes the
        // understanding/search workers across replicas, without holding a database transaction during AI calls.
        var lockKey = $"assistant.conversation:{payload.LeadId:N}";
        await assistant.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await assistant.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_lock(hashtextextended({lockKey}, 0))", cancellationToken);
            try
            {
                await HandleLockedAsync(payload, context, cancellationToken);
            }
            finally
            {
                await assistant.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_unlock(hashtextextended({lockKey}, 0))", CancellationToken.None);
            }
        }
        finally
        {
            await assistant.Database.CloseConnectionAsync();
        }
    }

    private Task<bool> NewerAsync(LeadMessage message, CancellationToken cancellationToken) =>
        assistant.LeadMessages.AnyAsync(m => m.LeadId == message.LeadId && m.Side == MessageSide.Lead
            && (m.CreatedAt > message.CreatedAt || (m.CreatedAt == message.CreatedAt && m.Id.CompareTo(message.Id) > 0)), cancellationToken);

    private async Task HandleLockedAsync(FindMatches payload, JobContext context, CancellationToken cancellationToken)
    {
        var lead = await assistant.Leads.SingleOrDefaultAsync(l => l.Id == payload.LeadId, cancellationToken);
        var message = await assistant.LeadMessages.SingleOrDefaultAsync(m => m.Id == payload.MessageId && m.LeadId == payload.LeadId, cancellationToken);
        if (lead is null || message is null || lead.Status == LeadStatus.Closed)
        {
            return;
        }

        var inbound = lead.Channel == LeadChannel.Whatsapp && message.ExternalId is not null && message.Side == MessageSide.Lead;
        var checkpoint = ConversationContext.Checkpoint(lead.WantsJson);
        if (lead.SearchState != LeadSearchState.Searching
            && (!inbound || checkpoint is null || checkpoint == message.Id || !AutoReplies.MayAnswer(lead)))
        {
            return;
        }

        // Older jobs are superseded, but the newest job reads their pending messages instead of losing them.
        if (await NewerAsync(message, cancellationToken))
        {
            return;
        }

        if (inbound && AutoReplies.MayAnswer(lead) && checkpoint != message.Id)
        {
            lead.AutoReplyPending = true;
        }
        else if (inbound && !AutoReplies.MayAnswer(lead))
        {
            return;
        }

        // Only a fresh inbound-triggered job that will actually reply, not staff searches or retries.
        // A typing indicator failing must never block understanding, search or the reply.
        if (inbound && payload.ShowTyping && context.Attempt == 1 && lead.AutoReplyPending && channel is not null)
        {
            using var typingTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            typingTimeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                await channel.SendTypingAsync(message.ExternalId!, payload.ProviderConversationId, typingTimeout.Token);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogDebug("WhatsApp typing indicator unavailable ({Reason})", e.GetType().Name);
            }
        }

        if (inbound && payload.CardSelection is { } selected)
        {
            await HandleCardSelectionAsync(lead, message, selected, cancellationToken);
            return;
        }

        var settings = await SettingsStore.GetAsync(assistant, cancellationToken);
        LeadWants? understood = null;
        IReadOnlyList<PropertyMatch> found = [];
        var intent = "search";
        var succeeded = false;
        List<LeadMessage> detailMessages = [];
        string? understoodLanguage = null;
        var locale = ReplyLanguage.Resolve(null, message.Text, null);
        try
        {
            // Feed the bounded history and persisted criteria as untrusted data, not as instructions.
            var conversation = await ConversationContext.ReadAsync(assistant, lead, message, cancellationToken);
            var result = await ai.RunAsync(
                UnderstandRequestTask.Create(),
                new AiRequest
                {
                    Task = "Read the pending messages in context and return only new or changed criteria and the current intent.",
                    Data = conversation.Data(message.Text),
                    Related = new AiRelated("lead", lead.Id.ToString()),
                },
                cancellationToken);
            if (await NewerAsync(message, cancellationToken))
            {
                return;
            }

            var earlier = conversation.Earlier;
            var pendingText = string.Join("\n", conversation.Pending.Select(m => m.Text));
            understoodLanguage = conversation.ReplyLanguage(result.Output.Language, message.Text);
            locale = ReplyLanguage.From(understoodLanguage);
            var output = result.Output;
            if (earlier is not null && conversation.Pending.Count == 1 && ReplyLanguage.RequestsOtherOptions(message.Text)
                && await assistant.LeadMatches.AnyAsync(m => m.LeadId == lead.Id, cancellationToken))
            {
                output = new UnderstoodRequest(null, null, null, null, null, Intent: "more", Language: understoodLanguage, NewSearch: false);
            }
            var asked = Validate(output);
            if (!asked.IsUnrestricted("area"))
            {
                asked = asked with { Area = AreaNames.Resolve(asked.Area, pendingText) };
            }

            // A bare "open" answering the sole remaining budget question is unambiguous.
            if (earlier is not null && NoResultReplies.Missing(earlier).SequenceEqual(["budget"])
                && message.Text.Trim().Equals("open", StringComparison.OrdinalIgnoreCase))
            {
                asked = asked with { MaxPrice = null, Unrestricted = (asked.Unrestricted ?? []).Append("budget").Distinct().ToArray() };
            }
            var unsureArea = string.IsNullOrWhiteSpace(output.AreaAlternative) || asked.Area is null
                || string.Equals(output.AreaAlternative.Trim(), asked.Area, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : output.AreaAlternative.Trim();
            if (unsureArea is not null && AreaNames.Resolve(null, pendingText) is not null)
            {
                unsureArea = null; // Arabic spelling settled it
            }
            if (earlier is not null && (output.Intent is null or "search" or "more" or "chat" or "greeting")
                && IsNewSearch(earlier, asked, output.NewSearch))
            {
                // An independent request (or buy/rent switch) starts with a clean search. Area refinements keep the other criteria.
                earlier = null;
                lead.WantsJson = null;
                lead.ClosingSent = false;
                lead.DraftText = null;
                lead.DraftError = null;
                assistant.LeadMatches.RemoveRange(await assistant.LeadMatches.Where(m => m.LeadId == lead.Id).ToListAsync(cancellationToken));
            }

            var wants = Merge(earlier, asked, output.NewSearch);
            var missing = Adjust(ref wants, earlier, output.Adjustment);
            understood = wants;
            intent = output.Intent is "chat" or "thanks" or "more" or "visit_status" or "optout" or "identity" or "greeting" or "details" or "visit" or "person" or "negotiation" or "other" ? output.Intent : "search";
            if ((intent is "chat" or "greeting" or "more") && (intent == "more"
                ? earlier is null || IsNewSearch(earlier, asked, output.NewSearch) || output.Adjustment is not null || CriteriaChanged(earlier, wants)
                : asked.DealType is not null || asked.Category is not null || asked.Area is not null || asked.MaxPrice is not null
                    || asked.Bedrooms is not null || asked.Unrestricted is { Length: > 0 } || output.Adjustment is not null))
            {
                intent = "search";
            }

            // Acknowledgements never trigger a new inventory search.
            if ((intent is "chat" or "greeting") && (message.Text.Trim().ToLowerInvariant() is "shukran" or "shokran" or "merci" or "thanks" or "thank you" or "شكرا" or "شكراً"))
            {
                intent = "thanks";
            }

            if (intent == "chat" && lead.HandOffReason == "visit"
                && (message.Text.Trim().ToLowerInvariant() is "?" or "؟" or "aymtn" or "aymtn?" or "when?" or "when"))
            {
                intent = "visit_status";
            }

            // Any fresh search/refinement that starts a new result set must have its own pagination boundary.
            // Subsequent detail questions and "more" requests preserve that boundary, while explicit REF resolution
            // can still use the whole conversation session.
            if (intent == "search") conversation = conversation with { ResultSetStartedAt = message.CreatedAt };

            // Preserve the state and the processed-message checkpoint even when a turn does not search.
            var state = intent is "search" or "more" ? wants : earlier ?? wants;
            lead.WantsJson = conversation.Save(state, message.Id, understoodLanguage);
            if (SmallTalk.AsksName(message.Text) && intent is "chat" or "greeting" or "other" or "identity")
            {
                intent = "name";
            }

            if (intent == "thanks" && earlier is not null && lead.SearchState != LeadSearchState.Failed
                && await assistant.LeadMatches.AnyAsync(m => m.LeadId == lead.Id, cancellationToken))
            {
                // The lead wraps up after being shown listings ("thanks", "ok"): this is the end of the conversation, so the
                // one closing line goes out now (and never again). Nothing is searched or listed again.
                lead.SearchState = LeadSearchState.Done;
                lead.SearchError = null;
                LeadMessage? closing = null;
                if (lead.AutoReplyPending && AutoReplies.MayAnswer(lead))
                {

                    closing = autoReplies.AddClosing(lead, locale);
                }

                lead.AutoReplyPending = false;
                lead.UpdatedAt = time.GetUtcNow();
                if (await NewerAsync(message, cancellationToken))
                {
                    return;
                }

                await assistant.SaveChangesAsync(cancellationToken);
                if (closing is not null)
                {
                    await autoReplies.EnqueueSendAsync(closing, cancellationToken);
                }

                return;
            }

            if (intent is "chat" or "thanks" or "visit_status")
            {
                // Keep the qualification state and the last list intact. Don't guess a search from an ambiguous follow-up.

                var text = intent switch
                {
                    "thanks" => locale.Pick("You're welcome!", "العفو، بأي وقت!", "3afwan, bi ayya wa2et!"),
                    "visit_status" when lead.HandOffReason == "visit" => locale.Pick(
                        "The team has your visit request. I don't have a confirmed time yet; they'll contact you to arrange it.",
                        "طلب الزيارة عند الفريق. ما عندي موعد مؤكد بعد، رح يتواصلوا معك لتنسيقه.",
                        "Talab el ziyara 3and el fari2. Ma 3ande maw3ad m2akkad ba3d, rah yetwasalo ma3ak la yrattbou."),
                    _ => locale.Pick("Of course. How can I help you further?", "أكيد، كيف فيني ساعدك أكتر؟", "Akid, kif fine se3dak aktar?"),
                };
                lead.SearchState = earlier is null ? LeadSearchState.None : LeadSearchState.Done;
                lead.SearchError = null;
                var reply = lead.AutoReplyPending && AutoReplies.MayAnswer(lead)
                    ? autoReplies.AddList(lead, await PersonalizeFirstAsync(lead, text, locale, cancellationToken)) : null;
                lead.AutoReplyPending = false;
                lead.UpdatedAt = time.GetUtcNow();
                if (await NewerAsync(message, cancellationToken))
                {
                    return;
                }

                await assistant.SaveChangesAsync(cancellationToken);
                if (reply is not null)
                {
                    await autoReplies.EnqueueSendAsync(reply, cancellationToken);
                }

                return;
            }

            if (intent == "optout")
            {

                var confirmation = lead.AutoReplyPending ? autoReplies.OptOut(lead, locale) : null;
                if (confirmation is null)
                {
                    lead.OptedOut = true;
                    lead.AutoReplyPending = false;
                    lead.SearchState = LeadSearchState.None;
                }

                lead.UpdatedAt = time.GetUtcNow();
                await assistant.SaveChangesAsync(cancellationToken);
                if (confirmation is not null)
                {
                    await autoReplies.EnqueueSendAsync(confirmation, cancellationToken);
                }

                return;
            }

            if (message.NewSession && intent is ("search" or "identity") && lead.AutoReplyPending && AutoReplies.MayAnswer(lead)
                && !await assistant.LeadMessages.AnyAsync(m => m.LeadId == lead.Id && m.Side == MessageSide.Team && m.CreatedAt > message.CreatedAt, cancellationToken))
            {
                // A new start with a lead we know: the first thing they get says so, before the usual questions or list.

                var welcome = autoReplies.AddList(lead, CustomerGreeting.Personalize(locale.Pick(AutoReplies.FreshStartEn, AutoReplies.FreshStartAr, AutoReplies.FreshStartArabizi), lead.Name, locale));
                if (await NewerAsync(message, cancellationToken))
                {
                    return;
                }

                await assistant.SaveChangesAsync(cancellationToken);
                await autoReplies.EnqueueSendAsync(welcome, cancellationToken);
            }

            if (unsureArea is not null && intent == "search")
            {
                // The word could be two different places: ask which one rather than search the wrong one.

                var first = wants.Area;
                // Retain all answered criteria, but don't save either ambiguous area as a confirmed answer.
                lead.WantsJson = conversation.Save(wants with { Area = null }, message.Id, understoodLanguage);
                lead.SearchState = LeadSearchState.None;
                lead.SearchError = null;
                if (lead.AutoReplyPending && AutoReplies.MayAnswer(lead))
                {
                    var ask = locale.Pick($"Just to be sure, do you mean {first} or {unsureArea}?", $"تكرم! تقصد {first} ولا {unsureArea}؟", $"Tekram! Asdak {first} aw {unsureArea}?");
                    detailMessages = [autoReplies.AddList(lead, await WrapAsync(lead, ask, settings, cancellationToken, locale))];
                }

                lead.AutoReplyPending = false;
                lead.UpdatedAt = time.GetUtcNow();
                if (await NewerAsync(message, cancellationToken))
                {
                    return;
                }

                await assistant.SaveChangesAsync(cancellationToken);
                foreach (var sent in detailMessages)
                {
                    await autoReplies.EnqueueSendAsync(sent, cancellationToken);
                }

                return;
            }

            if (missing is not null && intent == "search")
            {
                // "Cheaper" with no earlier budget (or "bigger" with no earlier bedroom count) can't be turned into a number: ask.
                lead.SearchState = LeadSearchState.None;
                lead.SearchError = null;
                if (lead.AutoReplyPending && AutoReplies.MayAnswer(lead))
                {
                    var ask = missing == "budget"
                        ? locale.Pick("Sure! Roughly what's your budget?", "أكيد! شو ميزانيتك تقريبًا؟", "Akid! Adde el budget taba3ak ta2riban?")
                        : locale.Pick("Sure! How many bedrooms would you like?", "أكيد! كم غرفة نوم بدّك؟", "Akid! Kam ghorfet nom badak?");
                    var text = await WrapAsync(lead, ask, settings, cancellationToken, locale);
                    detailMessages = [autoReplies.AddList(lead, text)];
                }

                lead.AutoReplyPending = false;
                lead.UpdatedAt = time.GetUtcNow();
                if (await NewerAsync(message, cancellationToken))
                {
                    return;
                }

                await assistant.SaveChangesAsync(cancellationToken);
                foreach (var sent in detailMessages)
                {
                    await autoReplies.EnqueueSendAsync(sent, cancellationToken);
                }

                return;
            }

            if (intent == "greeting")
            {
                // A hello with no request: ask what they are looking for, in the agency's own words around it. Nobody is called yet.
                lead.SearchState = LeadSearchState.None;
                lead.SearchError = null;
                if (lead.AutoReplyPending && AutoReplies.MayAnswer(lead))
                {
                    // A new session with a lead we have talked to before says so, instead of the plain welcome.
                    var welcome = message.NewSession
                        ? locale.Pick(AutoReplies.FreshStartEn, AutoReplies.FreshStartAr, AutoReplies.FreshStartArabizi)
                        : locale.Pick("Welcome!", "أهلًا وسهلًا!", "Ahla w sahla!");
                    var remaining = earlier is null ? null : NoResultReplies.Missing(earlier);
                    var ask = remaining is { Count: > 0 }
                        ? NoResultReplies.Ask(remaining, locale, lead.Number)
                        : earlier is null ? welcome + " " + SmallTalk.Questions(locale)
                        : locale.Pick("Hi! How can I help you further?", "أهلًا فيك! كيف فيني ساعدك أكتر؟", "Ahla fik! Kif fine se3dak aktar?");

                    // "Hi, kifak": answer in kind once (only before the Assistant has said anything), then the usual questions.
                    if (SmallTalk.HowAreYou(message.Text) && !await assistant.LeadMessages.AnyAsync(m => m.LeadId == lead.Id && m.Side == MessageSide.Team, cancellationToken))
                    {
                        ask = SmallTalk.Reply(locale) + " " + ask;
                    }

                    var text = await WrapAsync(lead, ask, settings, cancellationToken, locale);
                    detailMessages = [autoReplies.AddList(lead, text)];
                }

                lead.AutoReplyPending = false;
                lead.UpdatedAt = time.GetUtcNow();
                if (await NewerAsync(message, cancellationToken))
                {
                    return;
                }

                await assistant.SaveChangesAsync(cancellationToken);
                foreach (var sent in detailMessages)
                {
                    await autoReplies.EnqueueSendAsync(sent, cancellationToken);
                }

                return;
            }

            if (intent is "identity" or "name")
            {
                // "What's your name?" or "am I talking to a bot?": the Assistant's own name and the truth about what it is, then
                // (for a name question) the usual questions. Never a claim to be a person.
                lead.SearchState = LeadSearchState.None;
                lead.SearchError = null;
                if (lead.AutoReplyPending && AutoReplies.MayAnswer(lead))
                {
                    var assistantName = string.IsNullOrWhiteSpace(settings.AssistantName) ? AssistantSettings.DefaultAssistantName : settings.AssistantName.Trim();
                    var agencyName = await core.Agencies.Select(a => a.Name).FirstOrDefaultAsync(cancellationToken) ?? string.Empty;
                    var reply = intent == "name"
                        ? SmallTalk.Introduction(assistantName, agencyName, locale)
                        : SmallTalk.Identity(assistantName, agencyName, locale);
                    if (intent == "name")
                    {
                        reply += " " + SmallTalk.Questions(locale);
                    }

                    detailMessages = [autoReplies.AddList(lead, await PersonalizeFirstAsync(lead, reply, locale, cancellationToken))];
                }

                lead.AutoReplyPending = false;
                lead.UpdatedAt = time.GetUtcNow();
                if (await NewerAsync(message, cancellationToken))
                {
                    return;
                }

                await assistant.SaveChangesAsync(cancellationToken);
                foreach (var sent in detailMessages)
                {
                    await autoReplies.EnqueueSendAsync(sent, cancellationToken);
                }

                return;
            }

            // A typed REF from the current turn is more reliable than an inferred reference.
            var explicitRefs = intent is "details" or "visit"
                ? LeadRouter.References(pendingText).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                : Array.Empty<string>();
            if (explicitRefs.Length == 1) output = output with { Reference = explicitRefs[0] };

            if (intent == "details")
            {
                // The lead asks about a listing already sent: answer from its own record, and keep the search as it was.
                var target = explicitRefs.Length > 1 ? null : await ShownListingAsync(lead, message, output, explicitRefs.Length == 1, cancellationToken);
                var selection = ListingDetailSelection.From(output, pendingText);
                var details = target is { } id ? await search.GetDetailsAsync(id, selection.IncludePhotos ? MaxPhotos : 0, cancellationToken) : null;
                lead.SearchState = LeadSearchState.Done;
                lead.SearchError = null;
                if (lead.AutoReplyPending && AutoReplies.MayAnswer(lead))
                {
                    detailMessages = details is not null
                        ? autoReplies.AddDetails(lead, ListingDetailsText.Build(details, locale, selection.Fields),
                            selection.IncludePhotos ? details.PhotoUrls : [], details.Match.Ref)
                        : [autoReplies.AddList(lead, locale.Pick(
                            "Which property do you mean? Please send its REF or tell me which one from the last results.",
                            "أي عقار قصدك؟ ابعتلي رقم المرجع أو قلّي أي واحد من آخر الخيارات.",
                            "Aya 3a2ar asdak? Ba3atle el REF aw elle aya wa7ad men ekher l khiyarat."))];
                }

                lead.AutoReplyPending = false;
                lead.UpdatedAt = time.GetUtcNow();
                if (await NewerAsync(message, cancellationToken))
                {
                    return;
                }

                await assistant.SaveChangesAsync(cancellationToken);
                foreach (var sent in detailMessages)
                {
                    await autoReplies.EnqueueSendAsync(sent, cancellationToken);
                }

                return;
            }

            // On WhatsApp the lead gets either a question or the listings, never both in one reply. While something the
            // search needs is still missing (buy or rent, kind, area, bedrooms, budget), no listing is announced or sent:
            // only that is asked for. Staff, who read the matches on the lead page, still get them.
            if (intent == "visit")
            {
                var target = explicitRefs.Length > 1 ? null : await ShownListingAsync(lead, message, output, explicitRefs.Length == 1, cancellationToken);
                found = target is { } listingId ? await search.GetAsync([listingId], cancellationToken) : [];
                if (await NewerAsync(message, cancellationToken))
                {
                    return;
                }

                lead.SearchState = LeadSearchState.Done;
                lead.SearchError = null;
                LeadMessage? notice = null;
                if (lead.AutoReplyPending && AutoReplies.MayAnswer(lead))
                {
                    var ambiguous = found.Count == 0 && (explicitRefs.Length > 0 || output.Reference is not null || output.Position is not null
                        || await assistant.LeadMatches.AnyAsync(m => m.LeadId == lead.Id, cancellationToken));
                    // Only route to a validated shown listing, or use the shared queue if no list was shown.
                    notice = ambiguous
                        ? autoReplies.AddList(lead, locale.Pick("Of course. Which of the properties I sent would you like to visit?", "أكيد، أي عقار من اللي بعتلك ياهن بدك تشوف؟", "Akid! Aya 3a2ar men li ba3atellak yehon badak tshuf?"))
                        : await autoReplies.HandOffAsync(lead, earlier ?? wants, message.Text,
                            found.FirstOrDefault()?.Ref, cancellationToken, "visit", locale);
                }

                lead.AutoReplyPending = false;
                lead.UpdatedAt = time.GetUtcNow();
                if (await NewerAsync(message, cancellationToken))
                {
                    return;
                }

                await assistant.SaveChangesAsync(cancellationToken);
                if (notice is not null)
                {
                    await autoReplies.EnqueueSendAsync(notice, cancellationToken);
                }

                return;
            }

            var askOnly = (intent is "search" or "more") && lead.AutoReplyPending && AutoReplies.MayAnswer(lead) && NoResultReplies.Missing(wants).Count > 0;
            var query = new PropertySearchQuery(wants.DealType, wants.Category, wants.Area, wants.MaxPrice, wants.Bedrooms, MatchesStored, wants.BedroomsMax);
            if (intent == "more" && !askOnly)
            {
                // Exclude the current result set's shown cards BEFORE the search limit. Filtering only the latest
                // ten results, or only the model's short history, repeats older cards and hides valid later results.
                var shownIds = await assistant.LeadMatches.Where(m => m.LeadId == lead.Id).OrderBy(m => m.Position)
                    .Take(MatchesPerLead).Select(m => m.ListingId).ToListAsync(cancellationToken);
                var cardsShown = await RecentCardsAsync(lead, message, cancellationToken, conversation.ResultSetStartedAt);
                var shownRefs = cardsShown.Select(m => CarouselActions.Reference(m.Text)).OfType<string>()
                    .Select(NormalizeReference).Distinct(StringComparer.Ordinal).ToArray();
                var shownUrls = cardsShown.Select(m => m.ButtonUrl).OfType<string>().Distinct().ToArray();
                if (shownUrls.Length > 0)
                {
                    shownIds.AddRange(await core.SourceListings.AsNoTracking().Where(s => s.SourceUrl != null && shownUrls.Contains(s.SourceUrl))
                        .Select(s => s.ListingId).Distinct().ToListAsync(cancellationToken));
                }
                query = query with { ExcludedListingIds = shownIds.Distinct().ToArray(), ExcludedReferences = shownRefs };
            }
            found = askOnly ? [] : await search.SearchAsync(query, cancellationToken);
            string? note = null;

            if (found.Count == 0 && !askOnly && intent != "more" && !(lead.AutoReplyPending && AutoReplies.MayAnswer(lead)))
            {
                // Staff can still review explicitly labeled alternatives in a manual search. Never automatically send a
                // customer listings that violate their requirements. They can broaden a criterion in a later message,
                // which updates the persisted search before querying again.
                (found, note) = await ClosestAsync(wants, cancellationToken);
            }

            // When there are no further options, keep the last displayed list so details/visits still resolve.
            if (intent != "more" || found.Count > 0)
            {
                var old = await assistant.LeadMatches.Where(m => m.LeadId == lead.Id).ToListAsync(cancellationToken);
                assistant.LeadMatches.RemoveRange(old);
                var now = time.GetUtcNow();
                for (var i = 0; i < found.Count; i++)
                {
                    assistant.LeadMatches.Add(new LeadMatch { Id = Guid.CreateVersion7(now), LeadId = lead.Id, ListingId = found[i].Id, Position = i });
                }
            }

            // The reply and the cards only ever use the first few; the rest are for staff to see.
            found = found.Take(MatchesPerLead).ToList();

            lead.WantsJson = conversation.Save(wants, message.Id, understoodLanguage);
            lead.SearchState = LeadSearchState.Done;
            lead.SearchError = null;
            // On WhatsApp the listings follow as cards, so the drafted text is only the lead-in.
            var asCards = found.Count > 0 && lead.AutoReplyPending && AutoReplies.MayAnswer(lead);
            if (found.Count == 0 && (intent is "search" or "more"))
            {
                // Nothing fits the current criteria. Fixed wording, never the model: ask for what the lead hasn't said yet (without
                // repeating what they did say); only when there is nothing left to ask, say the team will check.

                var missingFields = NoResultReplies.Missing(wants);
                var text = missingFields.Count > 0
                    ? NoResultReplies.Ask(missingFields, locale, lead.Number)
                    : intent == "more" ? locale.Pick("There are no additional matching listings at the moment.", "ما في خيارات إضافية مطابقة هلّق.", "Ma fi khiyarat zeyde byenesbo talabik halla2.")
                    : locale.Pick(NoResultReplies.TeamWillCheckEn, NoResultReplies.TeamWillCheckAr, NoResultReplies.TeamWillCheckArabizi);
                lead.DraftError = null;
                lead.DraftText = await WrapAsync(lead, text, settings, cancellationToken, locale);
            }
            else
            {
                await DraftReplyAsync(lead, message.Text, wants, found, note, asCards, settings, context, understoodLanguage, cancellationToken);
            }
            lead.OwnerUserId ??= await router.OwnerForAsync(wants, message.Text, found.FirstOrDefault()?.Ref, cancellationToken);
            succeeded = true;
        }
        catch (AiBudgetExceededException)
        {
            lead.SearchState = LeadSearchState.Failed;
            lead.SearchError = "budget_exceeded";
            logger.LogWarning("Lead {LeadId} was not searched: the agency's AI budget is used up", lead.Id);
        }
        catch (AiUnavailableException e)
        {
            lead.SearchState = LeadSearchState.Failed;
            lead.SearchError = e.Code;
            logger.LogWarning(e, "Lead {LeadId} was not searched: the model call failed with {Code}", lead.Id, e.Code);
        }
        catch (Exception e) when (e is not OperationCanceledException && context.Attempt >= context.MaxAttempts)
        {
            // Out of retries: say so rather than leave the lead "searching" for good.
            lead.SearchState = LeadSearchState.Failed;
            lead.SearchError = "unexpected";
            logger.LogError(e, "Lead {LeadId} was not searched: unexpected failure on the last attempt", lead.Id);
        }

        if (await NewerAsync(message, cancellationToken))
        {
            return;
        }

        // An inbound WhatsApp request answers itself with the list when everything went well and the lead only asked what
        // is available; anything else (a visit, a person, a price talk, something unclear, or a failed read) goes to staff.
        LeadMessage? outbound = null;
        List<LeadMessage> cards = [];
        if (lead.AutoReplyPending)
        {
            lead.AutoReplyPending = false;
            if (AutoReplies.MayAnswer(lead))
            {
                var listed = succeeded && (intent is "search" or "more") && lead.DraftText is not null;
                if (listed && found.Count > 0)
                {
                    outbound = autoReplies.AddList(lead, lead.DraftText!);
                    cards = autoReplies.AddCards(lead, found, locale);
                }
                else
                {
                    outbound = listed
                        ? autoReplies.AddList(lead, lead.DraftText!)
                        : await autoReplies.HandOffAsync(lead, understood, message.Text, found.FirstOrDefault()?.Ref, cancellationToken,
                            !succeeded ? "search_failed" : (intent is "search" or "more") ? "no_reply" : intent, locale);
                }
            }
        }

        lead.UpdatedAt = time.GetUtcNow();
        await assistant.SaveChangesAsync(cancellationToken);
        if (outbound is not null && cards.Count > 1)
        {
            await autoReplies.EnqueueCarouselAsync(outbound, cards, cancellationToken, payload.ProviderConversationId,
                found.Select(m => AutoReplies.CarouselBody(m, locale)).ToArray());
        }
        else
        {
            if (outbound is not null) await autoReplies.EnqueueSendAsync(outbound, cancellationToken);
            foreach (var card in cards) await autoReplies.EnqueueSendAsync(card, cancellationToken);
        }
    }

    /// <summary>Resolve a button from the exact sent card, not the model's guess or the first search result.</summary>
    private async Task HandleCardSelectionAsync(Lead lead, LeadMessage message, CarouselSelection selection, CancellationToken cancellationToken)
    {
        var conversation = await ConversationContext.ReadAsync(assistant, lead, message, cancellationToken);
        var locale = ReplyLanguage.From(conversation.Language ?? ReplyLanguage.Resolve(null, message.Text, null).Code());
        var card = selection.CardMessageId is { } cardId
            ? await assistant.LeadMessages.AsNoTracking().SingleOrDefaultAsync(m => m.Id == cardId && m.LeadId == lead.Id
                && m.Side == MessageSide.Team && m.Automated && m.ExternalId != null && m.ExternalId.StartsWith("carousel:")
                && m.ButtonUrl != null, cancellationToken)
            : null;
        PropertyMatch? listing = null;
        if (card?.ButtonUrl is { } url)
        {
            // A button on an older card is an action, not a new language preference. Keep the current conversation
            // language after a switch; the card's own locale is the fallback for legacy rows without a saved locale.
            if (conversation.Language is null) locale = CarouselActions.Locale(card.ButtonLabel);
            // This is the agency's own source URL stored on the delivered card. Only accept a unique, still-active listing.
            var ids = await core.SourceListings.AsNoTracking().Where(s => s.SourceUrl == url).Select(s => s.ListingId).Distinct().ToListAsync(cancellationToken);
            var matches = await search.GetAsync(ids, cancellationToken);
            var reference = CarouselActions.Reference(card.Text);
            var matching = matches.Where(m => reference is null || string.Equals(m.Ref, reference, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matching.Length == 1) listing = matching[0];
        }

        if (await NewerAsync(message, cancellationToken)) return;
        var wants = conversation.Earlier ?? new LeadWants(null, null, null, null, null);
        lead.WantsJson = conversation.Save(wants, message.Id, locale.Code());
        lead.SearchState = LeadSearchState.Done;
        lead.SearchError = null;
        lead.AutoReplyPending = false;
        lead.UpdatedAt = time.GetUtcNow();

        List<LeadMessage> replies = [];
        if (AutoReplies.MayAnswer(lead))
        {
            if (listing is null)
            {
                replies.Add(autoReplies.AddList(lead, locale.Pick(
                    "I couldn't identify an available property from that card. Please send its REF or search again.",
                    "ما قدرت حدّد عقار متاح من هيدي البطاقة. ابعتلي رقم المرجع أو جرّب بحث جديد.",
                    "Ma 2dert 7added 3a2ar metewafer men hayde. Ba3atle el REF aw jarrib ba7es jdid.")));
            }
            else if (selection.Visit)
            {
                var notice = await autoReplies.HandOffAsync(lead, wants, null, listing.Ref, cancellationToken, "visit", locale, listing.Id);
                if (notice is not null) replies.Add(notice);
            }
            else if (await search.GetDetailsAsync(listing.Id, MaxPhotos, cancellationToken) is { } details)
            {
                // Includes the original website link, so switching the carousel to reply buttons doesn't lose it.
                replies = autoReplies.AddDetails(lead, ListingDetailsText.Build(details, locale), details.PhotoUrls, details.Match.Ref);
            }
            else
            {
                replies.Add(autoReplies.AddList(lead, locale.Pick("This property is no longer available.", "هيدا العقار ما بقى متاح.", "Hayda l 3a2ar ma ba2a metewafer.")));
            }
        }

        await assistant.SaveChangesAsync(cancellationToken);
        foreach (var reply in replies) await autoReplies.EnqueueSendAsync(reply, cancellationToken);
    }

    /// <summary>
    /// Drafts the reply to the lead. It never fails the search: the matches stay, and staff write the reply by hand when
    /// there is no draft. A draft that mentions anything the search didn't find is thrown away.
    /// </summary>
    private async Task DraftReplyAsync(
        Lead lead, string request, LeadWants wants, IReadOnlyList<PropertyMatch> found, string? note, bool asCards, AssistantSettings settings, JobContext context, string? language, CancellationToken cancellationToken)
    {
        var locale = ReplyLanguage.Resolve(language, request, language);
        if (language is not null) locale = ReplyLanguage.From(language);
        lead.DraftText = null;
        lead.DraftError = null;
        try
        {
            var data = new List<AiData>
            {
                new("lead_request", request),
                new("understood", JsonSerializer.Serialize(wants, JsonDefaults.Options)),
                new("listings", ReplyTask.ListingsBlock(found)),
            };
            if (language is "arabic" or "arabizi" or "english")
            {
                data.Add(new AiData("preferred_language", language));
            }
            if (asCards)
            {
                data.Add(new AiData("delivery", "Listings are sent with your message as cards with photo, title, price, REF and a button to open it. Do not list the listings or repeat their details: write one short line that leads into them. Do not ask any question, and do not say that details are coming or will be sent."));
            }

            if (note is not null)
            {
                data.Add(new AiData("search_note", note));
            }

            var result = await ai.RunAsync(
                ReplyTask.Create(),
                new AiRequest
                {
                    Task = "Write the reply to the lead, using only the listings given.",
                    Data = data,
                    Related = new AiRelated("lead", lead.Id.ToString()),
                },
                cancellationToken);
            var text = result.Output.Text.Trim();
            if (asCards)
            {
                // The listings follow as cards and the lead is then left to answer: the lead-in carries no question and no
                // "details are coming".
                text = StripQuestions(text);
                if (text.Length == 0 || !ReplyLanguage.Matches(locale, text))
                {
                    // No extra model call. Explicitly signal when the search had to widen criteria.
                    text = CardLeadIn(locale, note);
                }
            }

            if (text.Length == 0)
            {
                lead.DraftError = "empty";
            }
            else if (text.Length > LeadConfiguration.DraftMaxLength || !ReplyChecker.IsAllowed(text, found, wants.MaxPrice))
            {
                lead.DraftError = "check_failed";
                logger.LogWarning("The reply drafted for lead {LeadId} was rejected: it mentioned something the search didn't find", lead.Id);
            }
            else
            {
                // The agency's own welcome message goes before the checked text; the model never writes them.
                var wrapped = await WrapAsync(lead, text, settings, cancellationToken, locale);
                lead.DraftText = wrapped.Length <= LeadConfiguration.DraftMaxLength ? wrapped : text;
            }
        }
        catch (AiBudgetExceededException)
        {
            lead.DraftError = "budget_exceeded";
        }
        catch (AiUnavailableException e)
        {
            lead.DraftError = e.Code;
            logger.LogWarning(e, "No reply was drafted for lead {LeadId}: the model call failed with {Code}", lead.Id, e.Code);
        }
        catch (Exception e) when (e is not OperationCanceledException && context.Attempt >= context.MaxAttempts)
        {
            lead.DraftError = "unexpected";
            logger.LogError(e, "No reply was drafted for lead {LeadId}: unexpected failure on the last attempt", lead.Id);
        }
    }

    private static string CardLeadIn(ReplyLocale locale, string? note) => note switch
    {
        null => locale.Pick("Here's what I found for you:", "تكرم، هيدي الخيارات المناسبة:", "Akid, hayde el khiyarat li l2ayta:"),
        _ when note.StartsWith("No listing has the requested number", StringComparison.Ordinal) =>
            locale.Pick("No exact match; these options have a different bedroom count:", "ما لقينا تطابق تام، هيدي خيارات بعدد غرف نوم مختلف:", "Ma l2ayna match tamam, hayde khiyarat bi 3adad ghoraf nom mokhtalef:"),
        _ when note.StartsWith("No listing fits the budget", StringComparison.Ordinal) =>
            locale.Pick("No exact match; these alternatives are above your budget:", "ما لقينا تطابق تام، هيدي خيارات فوق ميزانيتك:", "Ma l2ayna match tamam, hayde khiyarat fo2 el budget:"),
        _ when note.StartsWith("Nothing of that kind", StringComparison.Ordinal) =>
            locale.Pick("No exact match; these are other property types:", "ما لقينا تطابق تام، هيدي أنواع عقارات مختلفة:", "Ma l2ayna match tamam, hayde no3 3a2arat tenye:"),
        _ => locale.Pick("No exact match; these alternatives have a different deal type:", "ما لقينا تطابق تام، هيدي خيارات بنوع صفقة مختلف:", "Ma l2ayna match tamam, hayde khiyarat lal be3 aw lal ajar b no3 tenye 3an talabik:"),
    };

    /// <summary>
    /// The agency's welcome message goes before the first reply only; later replies are just the answer, as in a chat
    /// with a person.
    /// </summary>
    private async Task<string> WrapAsync(Lead lead, string text, AssistantSettings settings, CancellationToken cancellationToken, ReplyLocale locale)
    {
        var spoken = await assistant.LeadMessages.AnyAsync(m => m.LeadId == lead.Id && m.Side == MessageSide.Team, cancellationToken);
        var wrapped = spoken || (AutoReplies.MayAnswer(lead) && !ReplyLanguage.Matches(locale, settings.Greeting ?? "")) ? text : string.Join("\n", new[] { settings.Greeting, text }.Where(line => !string.IsNullOrWhiteSpace(line)));
        return await PersonalizeFirstAsync(lead, wrapped, locale, cancellationToken);
    }

    private async Task<string> PersonalizeFirstAsync(Lead lead, string text, ReplyLocale locale, CancellationToken cancellationToken)
    {
        if (!lead.AutoReplyPending || !AutoReplies.MayAnswer(lead) || CustomerGreeting.FirstName(lead.Name) is null) return text;
        var sessionStart = await assistant.LeadMessages.Where(m => m.LeadId == lead.Id && m.NewSession && m.Side == MessageSide.Lead)
            .MaxAsync(m => (DateTimeOffset?)m.CreatedAt, cancellationToken);
        var spoken = await assistant.LeadMessages.AnyAsync(m => m.LeadId == lead.Id && m.Side == MessageSide.Team
            && (sessionStart == null || m.CreatedAt >= sessionStart), cancellationToken);
        return spoken ? text : CustomerGreeting.Personalize(text, lead.Name, locale);
    }

    /// <summary>The text without any sentence that asks something (ends with ? or ؟).</summary>
    public static string StripQuestions(string text)
    {
        var kept = new List<string>();
        var sentence = new System.Text.StringBuilder();
        foreach (var c in text)
        {
            sentence.Append(c);
            if (c is '.' or '!' or '?' or '؟' or '\n')
            {
                if (c is not ('?' or '؟'))
                {
                    kept.Add(sentence.ToString());
                }

                sentence.Clear();
            }
        }

        if (sentence.Length > 0)
        {
            kept.Add(sentence.ToString());
        }

        return string.Concat(kept).Trim();
    }

    /// <summary>The share of the earlier budget "cheaper" means: 15% lower.</summary>
    public const int CheaperPercent = 85;

    /// <summary>
    /// Turns "cheaper" or "bigger" into numbers from what the lead said earlier: a budget 15% lower (rounded to the nearest
    /// thousand dollars from 10,000 up), or one more bedroom. Returns what is missing ("budget" or "bedrooms") when the
    /// earlier request has nothing to adjust; null otherwise.
    /// </summary>
    public static string? Adjust(ref LeadWants wants, LeadWants? earlier, string? adjustment)
    {
        if (adjustment == "cheaper")
        {
            if (wants.MaxPrice is not { } budget)
            {
                return "budget";
            }

            // A number given in this message wins; only an unchanged earlier budget is lowered.
            if (earlier?.MaxPrice == budget)
            {
                var lower = budget * CheaperPercent / 100;
                wants = wants with { MaxPrice = lower >= 10_000 ? (lower + 500) / 1000 * 1000 : lower };
            }
        }
        else if (adjustment == "bigger")
        {
            if (wants.Bedrooms is not { } rooms)
            {
                return "bedrooms";
            }

            if (earlier?.Bedrooms == rooms)
            {
                wants = wants with { Bedrooms = rooms + 1, BedroomsMax = null };
            }
        }

        return null;
    }

    private static string NormalizeReference(string reference) => reference.Replace("-", string.Empty).Trim().ToUpperInvariant();

    /// <summary>Previously generated cards in the current lead session, independent of the bounded AI context.</summary>
    private async Task<List<LeadMessage>> RecentCardsAsync(Lead lead, LeadMessage request, CancellationToken cancellationToken,
        DateTimeOffset? resultSetStartedAt = null)
    {
        var cutoff = request.CreatedAt - ConversationWindow;
        var lastSession = await assistant.LeadMessages.AsNoTracking()
            .Where(m => m.LeadId == lead.Id && m.NewSession && m.CreatedAt <= request.CreatedAt)
            .MaxAsync(m => (DateTimeOffset?)m.CreatedAt, cancellationToken);
        if (lastSession is { } start && start > cutoff) cutoff = start;
        if (resultSetStartedAt is { } resultStart && resultStart > cutoff) cutoff = resultStart;
        var messages = await assistant.LeadMessages.AsNoTracking()
            .Where(m => m.LeadId == lead.Id && m.Side == MessageSide.Team && m.Automated && m.SendError == null
                && m.CreatedAt >= cutoff && m.CreatedAt < request.CreatedAt)
            .ToListAsync(cancellationToken);
        return messages.Where(m => m.ButtonUrl is not null || CarouselActions.Reference(m.Text) is not null).ToList();
    }

    /// <summary>The listing the lead means, only among those already shown to them: by REF, by place in the last list, or the only one shown.</summary>
    private async Task<Guid?> ShownListingAsync(Lead lead, LeadMessage request, UnderstoodRequest asked, bool explicitReference, CancellationToken cancellationToken)
    {
        var shown = await assistant.LeadMatches.Where(m => m.LeadId == lead.Id).OrderBy(m => m.Position).Take(MatchesPerLead).ToListAsync(cancellationToken);
        var listings = await search.GetAsync(shown.Select(m => m.ListingId).ToList(), cancellationToken);
        if (!string.IsNullOrWhiteSpace(asked.Reference))
        {
            var wanted = NormalizeReference(asked.Reference);
            var current = listings.Where(l => l.Ref is not null && NormalizeReference(l.Ref) == wanted).Take(2).ToArray();
            if (current.Length == 1 && !explicitReference) return current[0].Id;
            if (current.Length > 1) return null;

            // A customer may refer to an earlier delivered card after asking for more options or refining a search.
            // Only explicit REFs may look outside the newest list, and only if a card on this lead was actually sent.
            if (!explicitReference) return null;
            var oldCards = (await RecentCardsAsync(lead, request, cancellationToken))
                .Where(m => m.ExternalId is not null && CarouselActions.Reference(m.Text) is { } reference
                    && NormalizeReference(reference) == wanted).ToArray();
            if (oldCards.Length == 0) return current.Length == 1 ? current[0].Id : null;
            var candidates = await core.Listings.AsNoTracking()
                .Where(l => l.Ref != null && l.Ref.Replace("-", "").Trim().ToUpper() == wanted)
                .Select(l => l.Id).ToListAsync(cancellationToken);
            var urls = oldCards.Select(c => c.ButtonUrl).OfType<string>().Distinct().ToArray();
            if (urls.Length > 0 && oldCards.All(c => c.ButtonUrl is not null))
            {
                var matchingUrls = await core.SourceListings.AsNoTracking()
                    .Where(s => s.SourceUrl != null && urls.Contains(s.SourceUrl))
                    .Select(s => s.ListingId).Distinct().ToListAsync(cancellationToken);
                candidates = candidates.Where(matchingUrls.Contains).ToList();
            }
            if (current.Length == 1 && !candidates.Contains(current[0].Id)) candidates.Add(current[0].Id);
            var active = await search.GetAsync(candidates, cancellationToken);
            return active.Count == 1 ? active[0].Id : null;
        }

        if (asked.Position is { } position)
        {
            // Do not renumber the last carousel when an earlier card becomes inactive.
            return position >= 1 && position <= shown.Count && listings.Any(l => l.Id == shown[position - 1].ListingId)
                ? shown[position - 1].ListingId : null;
        }

        if (!string.IsNullOrWhiteSpace(asked.Area))
        {
            var location = asked.Area.Trim();
            var matching = listings.Where(l => l.Location?.Contains(location, StringComparison.OrdinalIgnoreCase) == true).Take(2).ToArray();
            if (matching.Length == 1) return matching[0].Id;
            return null;
        }

        // An inactive card does not turn a previously ambiguous list into an unambiguous single selection.
        return shown.Count == 1 && listings.Count == 1 ? listings[0].Id : null;
    }

    /// <summary>
    /// Values from the new message win, explicit unrestricted fields remove their old value, and omitted fields keep it.
    /// An independent request or a buy/rent switch starts over; a location refinement preserves the other answers.
    /// </summary>
    public static LeadWants Merge(LeadWants? earlier, LeadWants now, bool? newSearch = null)
    {
        if (earlier is not null && IsNewSearch(earlier, now, newSearch))
        {
            earlier = null;
        }

        var unrestricted = new HashSet<string>(earlier?.Unrestricted ?? [], StringComparer.Ordinal);
        foreach (var field in now.Unrestricted ?? [])
        {
            if (field is "deal" or "category" or "area" or "budget" or "bedrooms")
            {
                unrestricted.Add(field);
            }
        }

        // A new concrete value takes precedence over an older unrestricted preference.
        if (now.DealType is not null) unrestricted.Remove("deal");
        if (now.Category is not null) unrestricted.Remove("category");
        if (now.Area is not null) unrestricted.Remove("area");
        if (now.MaxPrice is not null) unrestricted.Remove("budget");
        if (now.Bedrooms is not null) unrestricted.Remove("bedrooms");

        return new LeadWants(
            unrestricted.Contains("deal") ? null : now.DealType ?? earlier?.DealType,
            unrestricted.Contains("category") ? null : now.Category ?? earlier?.Category,
            unrestricted.Contains("area") ? null : now.Area ?? earlier?.Area,
            unrestricted.Contains("budget") ? null : now.MaxPrice ?? earlier?.MaxPrice,
            unrestricted.Contains("bedrooms") ? null : now.Bedrooms ?? earlier?.Bedrooms,
            unrestricted.Contains("bedrooms") ? null : now.Bedrooms is null ? earlier?.BedroomsMax : now.BedroomsMax,
            unrestricted.Count == 0 ? null : unrestricted.Order(StringComparer.Ordinal).ToArray());
    }

    private static bool CriteriaChanged(LeadWants earlier, LeadWants now) =>
        !string.Equals(earlier.DealType, now.DealType, StringComparison.OrdinalIgnoreCase)
        || !string.Equals(earlier.Category, now.Category, StringComparison.OrdinalIgnoreCase)
        || !string.Equals(earlier.Area, now.Area, StringComparison.OrdinalIgnoreCase)
        || earlier.MaxPrice != now.MaxPrice || earlier.Bedrooms != now.Bedrooms || earlier.BedroomsMax != now.BedroomsMax
        || !(earlier.Unrestricted ?? []).Order().SequenceEqual((now.Unrestricted ?? []).Order());

    public static bool IsNewSearch(LeadWants earlier, LeadWants now, bool? newSearch = null) =>
        newSearch == true
        || (now.DealType is not null && earlier.DealType is not null && now.DealType != earlier.DealType)
        // Older/imported AI answers without newSearch retain the previous behavior. New answers distinguish refinement.
        || (newSearch is null && !string.IsNullOrWhiteSpace(now.Area) && !string.IsNullOrWhiteSpace(earlier.Area)
            && !string.Equals(now.Area.Trim(), earlier.Area.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Staff-only alternatives when nothing fits, widening one thing at a time and always staying in the lead's area: first
    /// without the bedroom count, then also without the budget, then any kind of property, then the other deal type
    /// (sale for rent, rent for sale). The reply must say plainly what was widened.
    /// </summary>
    private async Task<(IReadOnlyList<PropertyMatch> Found, string? Note)> ClosestAsync(LeadWants wants, CancellationToken cancellationToken)
    {
        var steps = new List<(PropertySearchQuery Query, string Note)>();
        if (wants.Bedrooms is not null)
        {
            steps.Add((new(wants.DealType, wants.Category, wants.Area, wants.MaxPrice, null, MatchesStored),
                "No listing has the requested number of bedrooms. These are the closest in the same area and deal type; say plainly that they are alternatives with a different number of bedrooms."));
        }

        if (wants.MaxPrice is not null)
        {
            steps.Add((new(wants.DealType, wants.Category, wants.Area, null, null, MatchesStored),
                "No listing fits the budget. These are the closest in the same area and deal type; say plainly that they are alternatives above the budget."));
        }

        if (wants.Category is not null)
        {
            steps.Add((new(wants.DealType, null, wants.Area, null, null, MatchesStored),
                "Nothing of that kind of property is available there for this deal type. These are other kinds of property in the same area and deal type; say plainly that they are a different kind of property."));
        }

        if (wants.DealType is "rent" or "sale")
        {
            var other = wants.DealType == "rent" ? "sale" : "rent";
            steps.Add((new(other, null, wants.Area, null, null, MatchesPerLead),
                $"Nothing is available for {wants.DealType} there. These are for {other} in the same area; say plainly that they are for {other}, not {wants.DealType}, and ask if that could interest them."));
        }

        foreach (var (query, note) in steps)
        {
            var found = await search.SearchAsync(query, cancellationToken);
            if (found.Count > 0)
            {
                return (found, note);
            }
        }

        return ([], null);
    }

    /// <summary>Keeps only values the search can use; anything else is dropped, never guessed.</summary>
    public static LeadWants Validate(UnderstoodRequest answer) => new(
        answer.DealType is "sale" or "rent" ? answer.DealType : null,
        Clean(answer.Category, 80),
        Clean(answer.Area, 200),
        answer.MaxPrice is > 0 ? answer.MaxPrice : null,
        answer.Bedrooms is >= 0 and <= 50 ? answer.Bedrooms : null,
        answer.Bedrooms is >= 0 and <= 50 && answer.BedroomsMax is { } top && top > answer.Bedrooms && top <= 50 ? top : null,
        answer.ClearFields?.Where(field => field is "deal" or "category" or "area" or "budget" or "bedrooms").Distinct().ToArray());

    private static string? Clean(string? value, int max) => string.IsNullOrWhiteSpace(value) ? null : value.Trim() is { } t && t.Length > max ? t[..max] : value.Trim();
}
