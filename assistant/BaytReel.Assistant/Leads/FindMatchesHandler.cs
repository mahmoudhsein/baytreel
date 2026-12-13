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
    AutoReplies autoReplies,
    LeadRouter router,
    TimeProvider time,
    ILogger<FindMatchesHandler> logger)
    : IJobHandler<FindMatches>
{
    public const string JobType = "assistant.find_matches";

    public const int MatchesPerLead = 3;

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
            var earlier = lead.WantsJson is null ? null : JsonSerializer.Deserialize<LeadWants>(lead.WantsJson, JsonDefaults.Options);
            var wants = Merge(earlier, Validate(result.Output));
            understood = wants;
            intent = result.Output.Intent is "visit" or "person" or "negotiation" or "other" ? result.Output.Intent : "search";
            found = await search.SearchAsync(
                new PropertySearchQuery(wants.DealType, wants.Category, wants.Area, wants.MaxPrice, wants.Bedrooms, MatchesPerLead), cancellationToken);
            string? note = null;
            if (found.Count == 0)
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
            await DraftReplyAsync(lead, message.Text, wants, found, note, settings, context, cancellationToken);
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
        if (lead.AutoReplyPending)
        {
            lead.AutoReplyPending = false;
            if (AutoReplies.MayAnswer(lead))
            {
                outbound = succeeded && intent == "search" && lead.DraftText is { } text
                    ? autoReplies.AddList(lead, text)
                    : await autoReplies.HandOffAsync(lead, understood, message.Text, found.FirstOrDefault()?.Ref, cancellationToken);
            }
        }

        lead.UpdatedAt = time.GetUtcNow();
        await assistant.SaveChangesAsync(cancellationToken);
        if (outbound is not null)
        {
            await autoReplies.EnqueueSendAsync(outbound, cancellationToken);
        }
    }

    /// <summary>
    /// Drafts the reply to the lead. It never fails the search: the matches stay, and staff write the reply by hand when
    /// there is no draft. A draft that mentions anything the search didn't find is thrown away.
    /// </summary>
    private async Task DraftReplyAsync(
        Lead lead, string request, LeadWants wants, IReadOnlyList<PropertyMatch> found, string? note, AssistantSettings settings, JobContext context, CancellationToken cancellationToken)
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
                var wrapped = string.Join("\n", new[] { settings.Greeting, text, settings.Signoff }.Where(line => !string.IsNullOrWhiteSpace(line)));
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

    /// <summary>Values from the new message win; anything it doesn't mention is kept from before.</summary>
    public static LeadWants Merge(LeadWants? earlier, LeadWants now) => earlier is null
        ? now
        : new LeadWants(
            now.DealType ?? earlier.DealType,
            now.Category ?? earlier.Category,
            now.Area ?? earlier.Area,
            now.MaxPrice ?? earlier.MaxPrice,
            now.Bedrooms ?? earlier.Bedrooms);

    /// <summary>The closest listings when nothing fits: first without the bedroom count, then also without the budget.</summary>
    private async Task<(IReadOnlyList<PropertyMatch> Found, string? Note)> ClosestAsync(LeadWants wants, CancellationToken cancellationToken)
    {
        if (wants.Bedrooms is not null)
        {
            var found = await search.SearchAsync(new PropertySearchQuery(wants.DealType, wants.Category, wants.Area, wants.MaxPrice, null, MatchesPerLead), cancellationToken);
            if (found.Count > 0)
            {
                return (found, "No listing has exactly the requested number of bedrooms. These are the closest in the same area and deal type; say plainly that they are alternatives with a different number of bedrooms.");
            }
        }

        if (wants.MaxPrice is not null)
        {
            var found = await search.SearchAsync(new PropertySearchQuery(wants.DealType, wants.Category, wants.Area, null, null, MatchesPerLead), cancellationToken);
            if (found.Count > 0)
            {
                return (found, "No listing fits the budget. These are the closest in the same area and deal type; say plainly that they are alternatives above the budget.");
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
