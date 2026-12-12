using System.Text.Json;
using BaytReel.Assistant.Data;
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
    AssistantDbContext assistant, IAiService ai, IPropertySearchService search, TimeProvider time, ILogger<FindMatchesHandler> logger)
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
            var wants = Validate(result.Output);
            var found = await search.SearchAsync(
                new PropertySearchQuery(wants.DealType, wants.Category, wants.Area, wants.MaxPrice, wants.Bedrooms, MatchesPerLead), cancellationToken);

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

        lead.UpdatedAt = time.GetUtcNow();
        await assistant.SaveChangesAsync(cancellationToken);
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
