using System.Text.Json;
using BaytReel.Assistant.Data;
using BaytReel.Assistant.Settings;
using BaytReel.Core.Ai;
using BaytReel.Core.Common;
using BaytReel.Core.Jobs;
using BaytReel.Core.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BaytReel.Assistant.Leads;

public sealed record FindMatches(Guid LeadId, Guid MessageId);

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
    ILogger<FindMatchesHandler> logger)
    : IJobHandler<FindMatches>
{
    public const string JobType = "assistant.find_matches";

    public const int MatchesPerLead = 3;

    /// <summary>What a lead said earlier still counts for a new message sent within this long.</summary>
    public static readonly TimeSpan ConversationWindow = TimeSpan.FromHours(24);

    /// <summary>Photos sent with a listing's details.</summary>
    public const int MaxPhotos = 3;

    public async Task HandleAsync(FindMatches payload, JobContext context, CancellationToken cancellationToken)
    {
        var lead = await assistant.Leads.SingleOrDefaultAsync(l => l.Id == payload.LeadId, cancellationToken);
        var message = await assistant.LeadMessages.SingleOrDefaultAsync(m => m.Id == payload.MessageId && m.LeadId == payload.LeadId, cancellationToken);
        if (lead is null || message is null || lead.SearchState != LeadSearchState.Searching)
        {
            return;
        }

        // A newer message from the lead has its own job; this one is out of date.
        var newer = await assistant.LeadMessages.AnyAsync(
            m => m.LeadId == lead.Id && m.Side == MessageSide.Lead && (m.CreatedAt > message.CreatedAt || (m.CreatedAt == message.CreatedAt && m.Id.CompareTo(message.Id) > 0)),
            cancellationToken);
        if (newer)
        {
            return;
        }

        var settings = await SettingsStore.GetAsync(assistant, cancellationToken);
        LeadWants? understood = null;
        IReadOnlyList<PropertyMatch> found = [];
        var intent = "search";
        var succeeded = false;
        List<LeadMessage> detailMessages = [];
        string? understoodLanguage = null;
        try
        {
            // The lead is referred to the model by nothing at all: only the words, never the name or number.
            var result = await ai.RunAsync(
                UnderstandRequestTask.Create(),
                new AiRequest
                {
                    Task = "Read what the lead asked for and fill in the search criteria.",
                    Data = [new AiData("lead_request", message.Text)],
                    Related = new AiRelated("lead", lead.Id.ToString()),
                },
                cancellationToken);
            // A conversation is one search: what the lead said earlier stays, and only what they change now replaces it.
            // Only while the conversation is recent: a message after a long silence starts a new search.
            var previous = await assistant.LeadMessages
                .Where(m => m.LeadId == lead.Id && m.Side == MessageSide.Lead && m.CreatedAt < message.CreatedAt)
                .OrderByDescending(m => m.CreatedAt).Select(m => (DateTimeOffset?)m.CreatedAt).FirstOrDefaultAsync(cancellationToken);
            var earlier = lead.WantsJson is null || previous is not { } last || message.CreatedAt - last > ConversationWindow
                ? null
                : JsonSerializer.Deserialize<LeadWants>(lead.WantsJson, JsonDefaults.Options);
            var asked = Validate(result.Output);
            asked = asked with { Area = AreaNames.Resolve(asked.Area, message.Text) };
            var unsureArea = string.IsNullOrWhiteSpace(result.Output.AreaAlternative) || asked.Area is null
                || string.Equals(result.Output.AreaAlternative.Trim(), asked.Area, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : result.Output.AreaAlternative.Trim();
            if (unsureArea is not null && AreaNames.Resolve(null, message.Text) is not null)
            {
                unsureArea = null; // Arabic spelling settled it
            }
            if (earlier is not null && IsNewSearch(earlier, asked))
            {
                // Another area, or buy instead of rent (or the reverse): a different request. Nothing from the old one stays,
                // neither its criteria nor the listings shown for it.
                earlier = null;
                lead.WantsJson = null;
                lead.DraftText = null;
                lead.DraftError = null;
                assistant.LeadMatches.RemoveRange(await assistant.LeadMatches.Where(m => m.LeadId == lead.Id).ToListAsync(cancellationToken));
            }

            var wants = Merge(earlier, asked);
            understoodLanguage = result.Output.Language;
            var missing = Adjust(ref wants, earlier, result.Output.Adjustment);
            understood = wants;
            intent = result.Output.Intent is "chat" or "optout" or "identity" or "greeting" or "details" or "visit" or "person" or "negotiation" or "other" ? result.Output.Intent : "search";
            if (SmallTalk.AsksName(message.Text) && intent is "chat" or "greeting" or "other" or "identity")
            {
                intent = "name";
            }

            if (intent == "chat" && earlier is not null && lead.SearchState != LeadSearchState.Failed
                && await assistant.LeadMatches.AnyAsync(m => m.LeadId == lead.Id, cancellationToken))
            {
                // The lead wraps up after being shown listings ("thanks", "ok"): this is the end of the conversation, so the
                // one closing line goes out now (and never again). Nothing is searched or listed again.
                lead.SearchState = LeadSearchState.Done;
                lead.SearchError = null;
                LeadMessage? closing = null;
                if (lead.AutoReplyPending && AutoReplies.MayAnswer(lead))
                {
                    var arabic = settings.ReplyLanguage is "ar" || (settings.ReplyLanguage is not "en" && (result.Output.Language == "arabic" || AutoReplies.IsArabic(message.Text)));
                    closing = autoReplies.AddClosing(lead, arabic);
                }

                lead.AutoReplyPending = false;
                lead.UpdatedAt = time.GetUtcNow();
                await assistant.SaveChangesAsync(cancellationToken);
                if (closing is not null)
                {
                    await autoReplies.EnqueueSendAsync(closing, cancellationToken);
                }

                return;
            }

            if (intent == "chat")
            {
                // A short follow-up or acknowledgement inside a conversation continues it: search again on what is known.
                // With nothing known yet, it is treated as a hello and the lead is asked what they look for.
                intent = earlier is null ? "greeting" : "search";
            }

            if (intent == "optout")
            {
                var arabic = settings.ReplyLanguage is "ar" || (settings.ReplyLanguage is not "en" && (result.Output.Language == "arabic" || AutoReplies.IsArabic(message.Text)));
                var confirmation = lead.AutoReplyPending ? autoReplies.OptOut(lead, arabic) : null;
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
                var arabicStart = settings.ReplyLanguage is "ar" || (settings.ReplyLanguage is not "en" && (result.Output.Language == "arabic" || AutoReplies.IsArabic(message.Text)));
                var welcome = autoReplies.AddList(lead, arabicStart ? AutoReplies.FreshStartAr : AutoReplies.FreshStartEn);
                await assistant.SaveChangesAsync(cancellationToken);
                await autoReplies.EnqueueSendAsync(welcome, cancellationToken);
            }

            if (unsureArea is not null && intent == "search")
            {
                // The word could be two different places: ask which one rather than search the wrong one.
                var arabic = settings.ReplyLanguage is "ar" || (settings.ReplyLanguage is not "en" && (result.Output.Language == "arabic" || AutoReplies.IsArabic(message.Text)));
                var first = wants.Area;
                lead.SearchState = LeadSearchState.None;
                lead.SearchError = null;
                if (lead.AutoReplyPending && AutoReplies.MayAnswer(lead))
                {
                    var ask = arabic ? $"أكيد! هل تقصد {first} أم {unsureArea}؟" : $"Sure! Do you mean {first} or {unsureArea}?";
                    detailMessages = [autoReplies.AddList(lead, await WrapAsync(lead, ask, settings, cancellationToken))];
                }

                lead.AutoReplyPending = false;
                lead.UpdatedAt = time.GetUtcNow();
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
                    var arabic = settings.ReplyLanguage is "ar" || (settings.ReplyLanguage is not "en" && (result.Output.Language == "arabic" || AutoReplies.IsArabic(message.Text)));
                    var ask = (missing, arabic) switch
                    {
                        ("budget", true) => "أكيد! شو ميزانيتك تقريبًا حتى نعرض عليك خيارات أنسب؟",
                        ("budget", false) => "Sure! What budget do you have in mind, so we can show you better-fitting options?",
                        (_, true) => "أكيد! كم غرفة نوم بدّك؟",
                        _ => "Sure! How many bedrooms would you like?",
                    };
                    var text = await WrapAsync(lead, ask, settings, cancellationToken);
                    detailMessages = [autoReplies.AddList(lead, text)];
                }

                lead.AutoReplyPending = false;
                lead.UpdatedAt = time.GetUtcNow();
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
                    var arabic = settings.ReplyLanguage is "ar" || (settings.ReplyLanguage is not "en" && (result.Output.Language == "arabic" || AutoReplies.IsArabic(message.Text)));
                    var fresh = message.NewSession;
                    var ask = arabic
                        ? "أهلًا وسهلًا! شو نوع العقار يلي بتدور عليه؟ بدّك تشتري أو تستأجر، بأي منطقة، وكم غرفة نوم وميزانيتك؟"
                        : "Welcome! What kind of property are you looking for? Are you buying or renting, in which area, how many bedrooms and what budget?";
                    if (fresh)
                    {
                        // A new session with a lead we have talked to before: say so, instead of the plain welcome.
                        ask = (arabic ? AutoReplies.FreshStartAr : AutoReplies.FreshStartEn) + " " + ask[(ask.IndexOf(arabic ? "! " : "! ", StringComparison.Ordinal) + 2)..];
                    }

                    // "Hi, kifak": answer in kind once (only before the Assistant has said anything), then the usual questions.
                    if (SmallTalk.HowAreYou(message.Text) && !await assistant.LeadMessages.AnyAsync(m => m.LeadId == lead.Id && m.Side == MessageSide.Team, cancellationToken))
                    {
                        ask = SmallTalk.Reply(message.Text, arabic) + " " + ask;
                    }

                    var text = await WrapAsync(lead, ask, settings, cancellationToken);
                    detailMessages = [autoReplies.AddList(lead, text)];
                }

                lead.AutoReplyPending = false;
                lead.UpdatedAt = time.GetUtcNow();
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
                    var arabic = settings.ReplyLanguage is "ar" || (settings.ReplyLanguage is not "en" && (result.Output.Language == "arabic" || AutoReplies.IsArabic(message.Text)));
                    var assistantName = string.IsNullOrWhiteSpace(settings.AssistantName) ? AssistantSettings.DefaultAssistantName : settings.AssistantName.Trim();
                    var agencyName = await core.Agencies.Select(a => a.Name).FirstOrDefaultAsync(cancellationToken) ?? string.Empty;
                    var reply = intent == "name"
                        ? SmallTalk.Introduction(assistantName, agencyName, message.Text, arabic)
                        : SmallTalk.Identity(assistantName, agencyName, message.Text, arabic);
                    if (intent == "name")
                    {
                        reply += " " + SmallTalk.Questions(arabic);
                    }

                    detailMessages = [autoReplies.AddList(lead, reply)];
                }

                lead.AutoReplyPending = false;
                lead.UpdatedAt = time.GetUtcNow();
                await assistant.SaveChangesAsync(cancellationToken);
                foreach (var sent in detailMessages)
                {
                    await autoReplies.EnqueueSendAsync(sent, cancellationToken);
                }

                return;
            }

            if (intent == "details")
            {
                // The lead asks about a listing already sent: answer from its own record, and keep the search as it was.
                var target = await ShownListingAsync(lead, result.Output, cancellationToken);
                if (target is null)
                {
                    intent = "other";
                }
                else if (await search.GetDetailsAsync(target.Value, MaxPhotos, cancellationToken) is { } details)
                {
                    lead.SearchState = LeadSearchState.Done;
                    lead.SearchError = null;
                    if (lead.AutoReplyPending && AutoReplies.MayAnswer(lead))
                    {
                        var arabic = settings.ReplyLanguage is "ar" || (settings.ReplyLanguage is not "en" && (result.Output.Language == "arabic" || AutoReplies.IsArabic(message.Text)));
                        detailMessages = autoReplies.AddDetails(lead, ListingDetailsText.Build(details, arabic), details.PhotoUrls, details.Match.Ref);
                    }

                    lead.AutoReplyPending = false;
                    lead.UpdatedAt = time.GetUtcNow();
                    await assistant.SaveChangesAsync(cancellationToken);
                    foreach (var sent in detailMessages)
                    {
                        await autoReplies.EnqueueSendAsync(sent, cancellationToken);
                    }

                    return;
                }
                else
                {
                    intent = "other";
                }
            }

            // On WhatsApp the lead gets either a question or the listings, never both in one reply. While something the
            // search needs is still missing (buy or rent, kind, area, bedrooms, budget), no listing is announced or sent:
            // only that is asked for. Staff, who read the matches on the lead page, still get them.
            var askOnly = intent == "search" && lead.AutoReplyPending && AutoReplies.MayAnswer(lead) && NoResultReplies.Missing(wants).Count > 0;
            found = askOnly
                ? []
                : await search.SearchAsync(
                    new PropertySearchQuery(wants.DealType, wants.Category, wants.Area, wants.MaxPrice, wants.Bedrooms, MatchesPerLead), cancellationToken);
            string? note = null;
            if (found.Count == 0 && !askOnly)
            {
                // Nothing fits exactly: show the closest in the same area and deal type, worded as alternatives. The kind of
                // deal and the area are never relaxed, and the listings still come from the agency's own data.
                (found, note) = await ClosestAsync(wants, cancellationToken);
            }

            var old = await assistant.LeadMatches.Where(m => m.LeadId == lead.Id).ToListAsync(cancellationToken);
            assistant.LeadMatches.RemoveRange(old);
            var now = time.GetUtcNow();
            for (var i = 0; i < found.Count; i++)
            {
                assistant.LeadMatches.Add(new LeadMatch { Id = Guid.CreateVersion7(now), LeadId = lead.Id, ListingId = found[i].Id, Position = i });
            }

            lead.WantsJson = JsonSerializer.Serialize(wants, JsonDefaults.Options);
            lead.SearchState = LeadSearchState.Done;
            lead.SearchError = null;
            // On WhatsApp the listings follow as cards, so the drafted text is only the lead-in.
            var asCards = found.Count > 0 && lead.AutoReplyPending && AutoReplies.MayAnswer(lead);
            if (found.Count == 0 && intent == "search")
            {
                // Nothing fits, even loosened. Fixed wording, never the model: ask for what the lead hasn't said yet (without
                // repeating what they did say); only when there is nothing left to ask, say the team will check.
                var arabicReply = settings.ReplyLanguage is "ar" || (settings.ReplyLanguage is not "en" && (result.Output.Language == "arabic" || AutoReplies.IsArabic(message.Text)));
                var missingFields = NoResultReplies.Missing(wants);
                var text = missingFields.Count > 0
                    ? NoResultReplies.Ask(missingFields, arabicReply)
                    : arabicReply ? NoResultReplies.TeamWillCheckAr : NoResultReplies.TeamWillCheckEn;
                lead.DraftError = null;
                lead.DraftText = await WrapAsync(lead, text, settings, cancellationToken);
            }
            else
            {
                await DraftReplyAsync(lead, message.Text, wants, found, note, asCards, settings, context, cancellationToken);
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

        // An inbound WhatsApp request answers itself with the list when everything went well and the lead only asked what
        // is available; anything else (a visit, a person, a price talk, something unclear, or a failed read) goes to staff.
        LeadMessage? outbound = null;
        List<LeadMessage> cards = [];
        // The lead's own language and style decide the notice's language, so Arabizi gets Arabic, not English.
        var leadWritesArabic = understoodLanguage == "arabic" || AutoReplies.IsArabic(message.Text);
        if (lead.AutoReplyPending)
        {
            lead.AutoReplyPending = false;
            if (AutoReplies.MayAnswer(lead))
            {
                var listed = succeeded && intent == "search" && lead.DraftText is not null;
                if (listed && found.Count > 0)
                {
                    var arabic = settings.ReplyLanguage is "ar" || (settings.ReplyLanguage is not "en" && AutoReplies.IsArabic(message.Text));
                    outbound = autoReplies.AddList(lead, lead.DraftText!);
                    cards = autoReplies.AddCards(lead, found, arabic);
                }
                else
                {
                    outbound = listed
                        ? autoReplies.AddList(lead, lead.DraftText!)
                        : await autoReplies.HandOffAsync(lead, understood, message.Text, found.FirstOrDefault()?.Ref, cancellationToken,
                            !succeeded ? "search_failed" : intent == "search" ? "no_reply" : intent, leadWritesArabic);
                }
            }
        }

        lead.UpdatedAt = time.GetUtcNow();
        await assistant.SaveChangesAsync(cancellationToken);
        if (outbound is not null)
        {
            await autoReplies.EnqueueSendAsync(outbound, cancellationToken);
        }

        foreach (var card in cards)
        {
            await autoReplies.EnqueueSendAsync(card, cancellationToken);
        }
    }

    /// <summary>
    /// Drafts the reply to the lead. It never fails the search: the matches stay, and staff write the reply by hand when
    /// there is no draft. A draft that mentions anything the search didn't find is thrown away.
    /// </summary>
    private async Task DraftReplyAsync(
        Lead lead, string request, LeadWants wants, IReadOnlyList<PropertyMatch> found, string? note, bool asCards, AssistantSettings settings, JobContext context, CancellationToken cancellationToken)
    {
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
            if (asCards)
            {
                data.Add(new AiData("delivery", "Each listing is sent right after your message as its own card with photo, title, price, REF and a button to open it. Do not list the listings or repeat their details: write one short line that leads into them. Do not ask any question, and do not say that details are coming or will be sent."));
            }

            if (note is not null)
            {
                data.Add(new AiData("search_note", note));
            }

            if (settings.ReplyLanguage is "ar" or "en")
            {
                data.Add(new AiData("preferred_language", settings.ReplyLanguage == "ar" ? "Arabic" : "English"));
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
                if (text.Length == 0)
                {
                    text = AutoReplies.IsArabic(request) || settings.ReplyLanguage == "ar" ? "هي الخيارات المناسبة لطلبك:" : "Here are the listings that fit your request:";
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
                // The agency's own greeting and sign-off go around the checked text; the model never writes them.
                var wrapped = await WrapAsync(lead, text, settings, cancellationToken);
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

    /// <summary>
    /// The agency's greeting and sign-off go around the first reply only; later replies are just the answer, as in a chat
    /// with a person.
    /// </summary>
    private async Task<string> WrapAsync(Lead lead, string text, AssistantSettings settings, CancellationToken cancellationToken)
    {
        var spoken = await assistant.LeadMessages.AnyAsync(m => m.LeadId == lead.Id && m.Side == MessageSide.Team, cancellationToken);
        return spoken ? text : string.Join("\n", new[] { settings.Greeting, text, settings.Signoff }.Where(line => !string.IsNullOrWhiteSpace(line)));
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
                wants = wants with { Bedrooms = rooms + 1 };
            }
        }

        return null;
    }

    /// <summary>The listing the lead means, only among those already shown to them: by REF, by place in the list, or the only one shown.</summary>
    private async Task<Guid?> ShownListingAsync(Lead lead, UnderstoodRequest asked, CancellationToken cancellationToken)
    {
        var shown = await assistant.LeadMatches.Where(m => m.LeadId == lead.Id).OrderBy(m => m.Position).ToListAsync(cancellationToken);
        if (shown.Count == 0)
        {
            return null;
        }

        var listings = await search.GetAsync(shown.Select(m => m.ListingId).ToList(), cancellationToken);
        if (!string.IsNullOrWhiteSpace(asked.Reference))
        {
            var wanted = asked.Reference.Replace("-", string.Empty).Trim();
            return listings.FirstOrDefault(l => string.Equals((l.Ref ?? string.Empty).Replace("-", string.Empty), wanted, StringComparison.OrdinalIgnoreCase))?.Id;
        }

        if (asked.Position is { } position)
        {
            return position >= 1 && position <= listings.Count ? listings[position - 1].Id : null;
        }

        return listings.Count == 1 ? listings[0].Id : null;
    }

    /// <summary>
    /// Values from the new message win; anything it doesn't mention is kept from before. A message that moves to another
    /// area or the other kind of deal (buy instead of rent) is a different search, not a refinement: nothing is kept then.
    /// </summary>
    public static LeadWants Merge(LeadWants? earlier, LeadWants now) => earlier is null || IsNewSearch(earlier, now)
        ? now
        : new LeadWants(
            now.DealType ?? earlier.DealType,
            now.Category ?? earlier.Category,
            now.Area ?? earlier.Area,
            now.MaxPrice ?? earlier.MaxPrice,
            now.Bedrooms ?? earlier.Bedrooms);

    public static bool IsNewSearch(LeadWants earlier, LeadWants now) =>
        (now.DealType is not null && earlier.DealType is not null && now.DealType != earlier.DealType)
        || (!string.IsNullOrWhiteSpace(now.Area) && !string.IsNullOrWhiteSpace(earlier.Area)
            && !string.Equals(now.Area.Trim(), earlier.Area.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The closest listings when nothing fits, widening one thing at a time and always staying in the lead's area: first
    /// without the bedroom count, then also without the budget, then any kind of property, then the other deal type
    /// (sale for rent, rent for sale). The reply must say plainly what was widened.
    /// </summary>
    private async Task<(IReadOnlyList<PropertyMatch> Found, string? Note)> ClosestAsync(LeadWants wants, CancellationToken cancellationToken)
    {
        var steps = new List<(PropertySearchQuery Query, string Note)>();
        if (wants.Bedrooms is not null)
        {
            steps.Add((new(wants.DealType, wants.Category, wants.Area, wants.MaxPrice, null, MatchesPerLead),
                "No listing has exactly the requested number of bedrooms. These are the closest in the same area and deal type; say plainly that they are alternatives with a different number of bedrooms."));
        }

        if (wants.MaxPrice is not null)
        {
            steps.Add((new(wants.DealType, wants.Category, wants.Area, null, null, MatchesPerLead),
                "No listing fits the budget. These are the closest in the same area and deal type; say plainly that they are alternatives above the budget."));
        }

        if (wants.Category is not null)
        {
            steps.Add((new(wants.DealType, null, wants.Area, null, null, MatchesPerLead),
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
        answer.Bedrooms is >= 0 and <= 50 ? answer.Bedrooms : null);

    private static string? Clean(string? value, int max) => string.IsNullOrWhiteSpace(value) ? null : value.Trim() is { } t && t.Length > max ? t[..max] : value.Trim();
}
