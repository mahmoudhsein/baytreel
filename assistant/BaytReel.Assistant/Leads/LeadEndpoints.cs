using System.Text.Json;
using BaytReel.Assistant.Data;
using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Search;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BaytReel.Assistant.Leads;

/// <param name="Message">What the lead said first, if staff have it to hand.</param>
public sealed record CreateLeadRequest(string? Name, string? Phone, LeadChannel? Channel, string? Message);

/// <summary>The fields staff edit; anything left out is cleared, so send the whole lead.</summary>
public sealed record UpdateLeadRequest(string? Name, string? Phone, LeadChannel? Channel, string? Note);

public sealed record AddLeadMessageRequest(MessageSide? Side, string? Text);

public sealed record SetLeadStatusRequest(LeadStatus? Status);

/// <param name="LastMessage">The start of the latest message, for the list.</param>
public sealed record LeadSummary(Guid Id, int Number, string? Name, LeadChannel Channel, LeadStatus Status, string? LastMessage, DateTimeOffset LastActivityAt);

public sealed record LeadCounts(int New, int Waiting, int Closed);

public sealed record LeadsOverview(LeadCounts Counts, IReadOnlyList<LeadSummary> Items);

public sealed record LeadMessageResponse(Guid Id, MessageSide Side, string Text, DateTimeOffset CreatedAt);

/// <param name="Wants">What was understood from the lead's latest request; null until a search is done.</param>
/// <param name="Matches">The agency's listings that fit, up to 3.</param>
public sealed record LeadSearch(LeadSearchState State, string? Error, LeadWants? Wants, IReadOnlyList<PropertyMatch> Matches, LeadDraft Draft);

/// <param name="Text">The drafted reply; null when there is none (see <paramref name="Error"/>).</param>
public sealed record LeadDraft(string? Text, string? Error);

public sealed record LeadResponse(
    Guid Id,
    int Number,
    string? Name,
    string? Phone,
    LeadChannel Channel,
    LeadStatus Status,
    string? Note,
    IReadOnlyList<LeadMessageResponse> Messages,
    LeadSearch Search,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastActivityAt);

public static class LeadErrorCodes
{
    /// <summary>A closed lead takes no new messages; reopen it first.</summary>
    public const string LeadClosed = "lead_closed";

    /// <summary>There is nothing from the lead to search with yet.</summary>
    public const string NoRequest = "no_request";
}

/// <summary>
/// The lead book (docs/assistant-plan.md, step 1): staff log who got in touch and what was said. Everything staff do
/// to a lead is audited; nothing is sent to anyone.
/// </summary>
public static class LeadEndpoints
{
    private const int ListLimit = 200;

    private const int PreviewLength = 120;

    public static IEndpointRouteBuilder MapLeadEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/assistant/leads").WithTags("Assistant").RequireAgency().RequireProduct(Product.Assistant);
        group.MapGet("", List).WithName("AssistantLeads");
        group.MapPost("", Create).RequireAgency(MemberRole.Staff).WithName("AssistantCreateLead");
        group.MapGet("/{id:guid}", Get).WithName("AssistantLead");
        group.MapPut("/{id:guid}", Update).RequireAgency(MemberRole.Staff).WithName("AssistantUpdateLead");
        group.MapPost("/{id:guid}/messages", AddMessage).RequireAgency(MemberRole.Staff).WithName("AssistantAddLeadMessage");
        group.MapPost("/{id:guid}/draft-copied", DraftCopied).RequireAgency(MemberRole.Staff).WithName("AssistantLeadDraftCopied");
        group.MapPost("/{id:guid}/search", Search).RequireAgency(MemberRole.Staff).WithName("AssistantSearchLead");
        group.MapPost("/{id:guid}/status", SetStatus).RequireAgency(MemberRole.Staff).WithName("AssistantSetLeadStatus");
        return app;
    }

    private static async Task<Ok<LeadsOverview>> List(AssistantDbContext assistant, CancellationToken cancellationToken)
    {
        var leads = await assistant.Leads.AsNoTracking()
            .OrderByDescending(l => l.LastActivityAt).ThenByDescending(l => l.Id)
            .Take(ListLimit).ToListAsync(cancellationToken);
        var counts = await assistant.Leads.AsNoTracking().GroupBy(l => l.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        int Count(LeadStatus status) => counts.Where(c => c.Status == status).Sum(c => c.Count);

        var ids = leads.Select(l => l.Id).ToList();
        var latest = (await assistant.LeadMessages.AsNoTracking().Where(m => ids.Contains(m.LeadId))
                .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).ToListAsync(cancellationToken))
            .GroupBy(m => m.LeadId).ToDictionary(g => g.Key, g => g.First().Text);

        var items = leads.Select(l => new LeadSummary(
            l.Id, l.Number, l.Name, l.Channel, l.Status, latest.TryGetValue(l.Id, out var text) ? Preview(text) : null, l.LastActivityAt)).ToList();
        return TypedResults.Ok(new LeadsOverview(new LeadCounts(Count(LeadStatus.New), Count(LeadStatus.Waiting), Count(LeadStatus.Closed)), items));
    }

    private static async Task<Results<Ok<LeadResponse>, ValidationProblem>> Create(
        CreateLeadRequest request,
        AssistantDbContext assistant,
        CoreDbContext core,
        IPropertySearchService search,
        IJobQueue jobs,
        ITenantContext tenant,
        IOptions<PhoneOptions> phoneOptions,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var name = Clean(request.Name);
        if (name is { Length: > LeadConfiguration.NameMaxLength })
        {
            errors["name"] = [ValidationCodes.TooLong];
        }

        var phone = ParsePhone(request.Phone, phoneOptions.Value, errors);
        var message = Clean(request.Message);
        if (message is { Length: > LeadMessageConfiguration.TextMaxLength })
        {
            errors["message"] = [ValidationCodes.TooLong];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var now = time.GetUtcNow();
        var lead = new Lead
        {
            Id = Guid.CreateVersion7(now),
            Name = name,
            Phone = phone,
            Channel = request.Channel ?? LeadChannel.Other,
            Status = LeadStatus.New,
            SearchState = message is null ? LeadSearchState.None : LeadSearchState.Searching,
            Number = await assistant.Leads.MaxAsync(l => (int?)l.Number, cancellationToken) is { } last ? last + 1 : 1,
            CreatedByUserId = tenant.UserId!.Value,
            CreatedAt = now,
            UpdatedAt = now,
            LastActivityAt = now,
        };
        LeadMessage? firstMessage = null;
        await using (var transaction = await core.BeginSharedTransactionAsync(assistant, cancellationToken))
        {
            assistant.Leads.Add(lead);
            if (message is not null)
            {
                firstMessage = NewMessage(lead, MessageSide.Lead, message, tenant, now);
                assistant.LeadMessages.Add(firstMessage);
            }

            await assistant.SaveChangesAsync(cancellationToken);
            audit.Record(core, "assistant.lead_created", "lead", lead.Id.ToString(), after: new { lead.Id, lead.Number, lead.Channel });
            await core.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        // After the commit, so the job always finds the lead.
        if (firstMessage is not null)
        {
            await EnqueueSearchAsync(jobs, lead, firstMessage.Id, cancellationToken);
        }

        return TypedResults.Ok(await ResponseAsync(lead, assistant, search, cancellationToken));
    }

    private static async Task<Results<Ok<LeadResponse>, ProblemHttpResult>> Get(
        Guid id, AssistantDbContext assistant, IPropertySearchService search, CancellationToken cancellationToken)
    {
        var lead = await assistant.Leads.AsNoTracking().SingleOrDefaultAsync(l => l.Id == id, cancellationToken);
        return lead is null ? Problems.NotFound() : TypedResults.Ok(await ResponseAsync(lead, assistant, search, cancellationToken));
    }

    private static async Task<Results<Ok<LeadResponse>, ValidationProblem, ProblemHttpResult>> Update(
        Guid id,
        UpdateLeadRequest request,
        AssistantDbContext assistant,
        CoreDbContext core,
        IPropertySearchService search,
        IOptions<PhoneOptions> phoneOptions,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var lead = await assistant.Leads.SingleOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (lead is null)
        {
            return Problems.NotFound();
        }

        var errors = new Dictionary<string, string[]>();
        var name = Clean(request.Name);
        if (name is { Length: > LeadConfiguration.NameMaxLength })
        {
            errors["name"] = [ValidationCodes.TooLong];
        }

        var note = Clean(request.Note);
        if (note is { Length: > LeadConfiguration.NoteMaxLength })
        {
            errors["note"] = [ValidationCodes.TooLong];
        }

        var phone = ParsePhone(request.Phone, phoneOptions.Value, errors);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        lead.Name = name;
        lead.Phone = phone;
        lead.Note = note;
        lead.Channel = request.Channel ?? lead.Channel;
        lead.UpdatedAt = time.GetUtcNow();
        await using (var transaction = await core.BeginSharedTransactionAsync(assistant, cancellationToken))
        {
            await assistant.SaveChangesAsync(cancellationToken);
            audit.Record(core, "assistant.lead_updated", "lead", lead.Id.ToString());
            await core.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return TypedResults.Ok(await ResponseAsync(lead, assistant, search, cancellationToken));
    }

    private static async Task<Results<Ok<LeadResponse>, ValidationProblem, ProblemHttpResult>> AddMessage(
        Guid id,
        AddLeadMessageRequest request,
        AssistantDbContext assistant,
        IPropertySearchService search,
        IJobQueue jobs,
        ITenantContext tenant,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var lead = await assistant.Leads.SingleOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (lead is null)
        {
            return Problems.NotFound();
        }

        var text = Clean(request.Text);
        if (text is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["text"] = [ValidationCodes.Required] });
        }

        if (text.Length > LeadMessageConfiguration.TextMaxLength)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["text"] = [ValidationCodes.TooLong] });
        }

        if (request.Side is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["side"] = [ValidationCodes.Required] });
        }

        if (lead.Status == LeadStatus.Closed)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, LeadErrorCodes.LeadClosed, "Reopen the lead before adding to it.");
        }

        var now = time.GetUtcNow();
        var added = NewMessage(lead, request.Side.Value, text, tenant, now);
        assistant.LeadMessages.Add(added);
        lead.LastActivityAt = now;
        lead.UpdatedAt = now;
        var searchAgain = request.Side == MessageSide.Lead;
        if (searchAgain)
        {
            lead.SearchState = LeadSearchState.Searching;
            lead.SearchError = null;
        }

        await assistant.SaveChangesAsync(cancellationToken);
        if (searchAgain)
        {
            await EnqueueSearchAsync(jobs, lead, added.Id, cancellationToken);
        }

        return TypedResults.Ok(await ResponseAsync(lead, assistant, search, cancellationToken));
    }

    /// <summary>Records that staff copied a reply to send it (the text itself is not stored here).</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> DraftCopied(
        Guid id, AssistantDbContext assistant, CoreDbContext core, AuditLog audit, CancellationToken cancellationToken)
    {
        var lead = await assistant.Leads.AsNoTracking().SingleOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (lead is null)
        {
            return Problems.NotFound();
        }

        audit.Record(core, "assistant.reply_copied", "lead", lead.Id.ToString());
        await core.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>Tries the search again from the lead's latest message (after it failed, or to refresh the listings).</summary>
    private static async Task<Results<Ok<LeadResponse>, ProblemHttpResult>> Search(
        Guid id, AssistantDbContext assistant, IPropertySearchService search, IJobQueue jobs, TimeProvider time, CancellationToken cancellationToken)
    {
        var lead = await assistant.Leads.SingleOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (lead is null)
        {
            return Problems.NotFound();
        }

        var latest = await assistant.LeadMessages.Where(m => m.LeadId == lead.Id && m.Side == MessageSide.Lead)
            .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).FirstOrDefaultAsync(cancellationToken);
        if (latest is null)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, LeadErrorCodes.NoRequest, "Add what the lead asked for first.");
        }

        if (lead.SearchState != LeadSearchState.Searching)
        {
            lead.SearchState = LeadSearchState.Searching;
            lead.SearchError = null;
            lead.UpdatedAt = time.GetUtcNow();
            await assistant.SaveChangesAsync(cancellationToken);
            await EnqueueSearchAsync(jobs, lead, latest.Id, cancellationToken);
        }

        return TypedResults.Ok(await ResponseAsync(lead, assistant, search, cancellationToken));
    }

    private static Task<Guid> EnqueueSearchAsync(IJobQueue jobs, Lead lead, Guid messageId, CancellationToken cancellationToken) =>
        jobs.EnqueueAsync(
            new FindMatches(lead.Id, messageId),
            new EnqueueOptions { IdempotencyKey = $"assistant-find:{messageId:N}:{lead.UpdatedAt.UtcTicks}", Priority = JobPriority.Interactive },
            cancellationToken);

    private static async Task<Results<Ok<LeadResponse>, ValidationProblem, ProblemHttpResult>> SetStatus(
        Guid id,
        SetLeadStatusRequest request,
        AssistantDbContext assistant,
        IPropertySearchService search,
        CoreDbContext core,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var lead = await assistant.Leads.SingleOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (lead is null)
        {
            return Problems.NotFound();
        }

        if (request.Status is not { } status)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["status"] = [ValidationCodes.Required] });
        }

        var before = lead.Status;
        var now = time.GetUtcNow();
        lead.Status = status;
        lead.ClosedAt = status == LeadStatus.Closed ? now : null;
        lead.UpdatedAt = now;
        await using (var transaction = await core.BeginSharedTransactionAsync(assistant, cancellationToken))
        {
            await assistant.SaveChangesAsync(cancellationToken);
            if (before != status)
            {
                audit.Record(core, status == LeadStatus.Closed ? "assistant.lead_closed" : "assistant.lead_status_changed", "lead", lead.Id.ToString(),
                    before: new { Status = before }, after: new { Status = status });
                await core.SaveChangesAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }

        return TypedResults.Ok(await ResponseAsync(lead, assistant, search, cancellationToken));
    }

    private static LeadMessage NewMessage(Lead lead, MessageSide side, string text, ITenantContext tenant, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        LeadId = lead.Id,
        Side = side,
        Text = text,
        CreatedByUserId = tenant.UserId!.Value,
        CreatedAt = now,
    };

    private static async Task<LeadResponse> ResponseAsync(Lead lead, AssistantDbContext assistant, IPropertySearchService search, CancellationToken cancellationToken)
    {
        var listingIds = await assistant.LeadMatches.AsNoTracking().Where(m => m.LeadId == lead.Id)
            .OrderBy(m => m.Position).Select(m => m.ListingId).ToListAsync(cancellationToken);
        var matches = listingIds.Count == 0 ? [] : await search.GetAsync(listingIds, cancellationToken);
        var wants = lead.WantsJson is null ? null : JsonSerializer.Deserialize<LeadWants>(lead.WantsJson, JsonDefaults.Options);
        var messages = await assistant.LeadMessages.AsNoTracking().Where(m => m.LeadId == lead.Id)
            .OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).ToListAsync(cancellationToken);
        return new LeadResponse(
            lead.Id, lead.Number, lead.Name, lead.Phone, lead.Channel, lead.Status, lead.Note,
            messages.Select(m => new LeadMessageResponse(m.Id, m.Side, m.Text, m.CreatedAt)).ToList(),
            new LeadSearch(lead.SearchState, lead.SearchError, wants, matches, new LeadDraft(lead.DraftText, lead.DraftError)),
            lead.CreatedAt, lead.LastActivityAt);
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? ParsePhone(string? input, PhoneOptions options, Dictionary<string, string[]> errors)
    {
        var raw = Clean(input);
        if (raw is null)
        {
            return null;
        }

        if (PhoneNumberNormalizer.TryNormalize(raw, options.DefaultRegion, out var e164))
        {
            return e164;
        }

        errors["phone"] = [ValidationCodes.InvalidPhone];
        return null;
    }

    private static string Preview(string text)
    {
        var line = text.Split('\n', 2)[0].Trim();
        return line.Length <= PreviewLength ? line : line[..PreviewLength] + "…";
    }
}
