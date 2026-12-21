using System.Text.Json;
using BaytReel.Assistant.Data;
using BaytReel.Assistant.Settings;
using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Agencies;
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
/// <param name="OwnerName">Who follows the lead up.</param>
/// <param name="NeedsAgent">The lead needs a person but its REF named no listed agent, so staff pick one.</param>
/// <param name="Phone">The lead's phone, so the list can be searched by number.</param>
/// <param name="Refs">REFs of the properties found for the lead, for searching the list.</param>
/// <param name="Areas">Where the lead is looking and where its matched properties are, for searching the list.</param>
public sealed record LeadSummary(
    Guid Id,
    int Number,
    string? Name,
    LeadChannel Channel,
    LeadStatus Status,
    string? LastMessage,
    DateTimeOffset LastActivityAt,
    string? OwnerName,
    DateOnly? FollowUpOn,
    bool NeedsAgent = false,
    string? Phone = null,
    IReadOnlyList<string>? Refs = null,
    IReadOnlyList<string>? Areas = null);

/// <summary>One person on the agency's team, for choosing who follows a lead up.</summary>
public sealed record TeamMember(Guid UserId, string Name);

public sealed record LeadCounts(int New, int Waiting, int Closed);

public sealed record LeadsOverview(LeadCounts Counts, IReadOnlyList<LeadSummary> Items);

/// <param name="Automated">BaytReel sent it on its own.</param>
/// <param name="SendError">Why a WhatsApp message could not be sent; null otherwise.</param>
public sealed record LeadMessageResponse(Guid Id, MessageSide Side, string Text, DateTimeOffset CreatedAt, bool Automated = false, string? SendError = null, bool Transcribed = false, bool NewSession = false);

/// <param name="Wants">What was understood from the lead's latest request; null until a search is done.</param>
/// <param name="Matches">The agency's listings that fit, up to 10, best first.</param>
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
    string? OwnerAgentCode,
    DateOnly? FollowUpOn,
    IReadOnlyList<LeadMessageResponse> Messages,
    LeadSearch Search,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastActivityAt,
    bool HandedOff = false,
    bool OptedOut = false,
    DateTimeOffset? WindowClosesAt = null,
    string? StoppedReason = null,
    Guid? PreviousLeadId = null,
    DateTimeOffset? AgentAlertAt = null,
    string? AgentAlertStatus = null,
    string? AgentAlertName = null,
    string? HandOffReason = null,
    bool WhatsAppConsent = false);

/// <param name="Consent">Staff confirm the lead agreed to be messaged on WhatsApp; needed for the first message to a lead who has not written to us.</param>
public sealed record SendWhatsAppRequest(string? Text, bool? Consent = null);

/// <param name="Code">The consultant from the agency profile's Agents tab.</param>
/// <param name="Note">Optional words for the consultant, sent with the lead summary.</param>
public sealed record AssignAgentRequest(string? Code, string? Note = null);

public static class LeadErrorCodes
{
    /// <summary>A closed lead takes no new messages; reopen it first.</summary>
    public const string LeadClosed = "lead_closed";

    /// <summary>There is nothing from the lead to search with yet.</summary>
    public const string NoRequest = "no_request";

    /// <summary>The lead asked to stop; nothing is sent to them.</summary>
    public const string OptedOut = "opted_out";

    /// <summary>More than 24 hours since the lead last wrote: WhatsApp allows no free-form reply.</summary>
    public const string WindowClosed = "window_closed";

    /// <summary>Only a lead who wrote on WhatsApp can be answered there.</summary>
    public const string NotWhatsApp = "not_whatsapp";

    /// <summary>A lead needs at least a name, a phone number or a first message (a note, when editing).</summary>
    public const string LeadEmpty = "lead_empty";

    /// <summary>The first message on WhatsApp needs WhatsApp connected for the agency.</summary>
    public const string WhatsAppNotConnected = "whatsapp_not_connected";
}

/// <summary>
/// The lead book (docs/assistant-plan.md, step 1): staff log who got in touch and what was said. Everything staff do
/// to a lead is audited; nothing is sent to anyone.
/// </summary>
public static class LeadEndpoints
{
    private const int ListLimit = 200;

    private const int PreviewLength = 120;

    /// <summary>The alert status of a lead that needed a person but whose REF named no listed agent.</summary>
    private const string NoAgent = "no_agent";
    private const int AgentNoteMaxLength = 200;

    public static IEndpointRouteBuilder MapLeadEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/assistant/leads").WithTags("Assistant").RequireAgency().RequireProduct(Product.Assistant);
        group.MapGet("", List).WithName("AssistantLeads");
        app.MapGet("/api/assistant/team", Team).WithTags("Assistant").RequireAgency().RequireProduct(Product.Assistant).WithName("AssistantTeam");
        group.MapPost("", Create).RequireAgency(MemberRole.Staff).WithName("AssistantCreateLead");
        group.MapGet("/{id:guid}", Get).WithName("AssistantLead");
        group.MapPut("/{id:guid}", Update).RequireAgency(MemberRole.Staff).WithName("AssistantUpdateLead");
        group.MapPost("/{id:guid}/messages", AddMessage).RequireAgency(MemberRole.Staff).WithName("AssistantAddLeadMessage");
        group.MapPost("/{id:guid}/send", SendWhatsApp).RequireAgency(MemberRole.Staff).WithName("AssistantSendWhatsApp");
        group.MapPost("/{id:guid}/draft-copied", DraftCopied).RequireAgency(MemberRole.Staff).WithName("AssistantLeadDraftCopied");
        group.MapPost("/{id:guid}/search", Search).RequireAgency(MemberRole.Staff).WithName("AssistantSearchLead");
        group.MapPost("/{id:guid}/agent", AssignAgent).RequireAgency(MemberRole.Staff).WithName("AssistantAssignLeadAgent");
        group.MapPost("/{id:guid}/status", SetStatus).RequireAgency(MemberRole.Staff).WithName("AssistantSetLeadStatus");
        return app;
    }

    /// <summary>The agency's people, by the name colleagues see.</summary>
    private static async Task<Ok<IReadOnlyList<TeamMember>>> Team(CoreDbContext core, CancellationToken cancellationToken) =>
        TypedResults.Ok<IReadOnlyList<TeamMember>>(await TeamAsync(core, cancellationToken));

    private static async Task<List<TeamMember>> TeamAsync(CoreDbContext core, CancellationToken cancellationToken) =>
        (await core.Memberships.AsNoTracking().Include(m => m.User).ToListAsync(cancellationToken))
            .Select(m => new TeamMember(m.UserId, m.DisplayName ?? m.User?.Name ?? m.User?.Email?.Split('@')[0] ?? string.Empty))
            .OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    private static async Task<Ok<LeadsOverview>> List(AssistantDbContext assistant, CoreDbContext core, CancellationToken cancellationToken)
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

        var profile = await core.AgencyProfiles.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var consultants = (profile?.Agents() ?? []).GroupBy(a => a.Code, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Name is { Length: > 0 } n ? n : g.First().Code, StringComparer.OrdinalIgnoreCase);
        var matched = await assistant.LeadMatches.AsNoTracking().Where(m => ids.Contains(m.LeadId))
            .Select(m => new { m.LeadId, m.ListingId }).ToListAsync(cancellationToken);
        var listingIds = matched.Select(m => m.ListingId).Distinct().ToList();
        var listings = listingIds.Count == 0
            ? new Dictionary<Guid, (string? Ref, string? Location)>()
            : (await core.Listings.AsNoTracking().Where(x => listingIds.Contains(x.Id))
                .Select(x => new { x.Id, x.Ref, x.Location }).ToListAsync(cancellationToken))
                .ToDictionary(x => x.Id, x => (x.Ref, x.Location));
        var matchesByLead = matched.GroupBy(m => m.LeadId)
            .ToDictionary(g => g.Key, g => g.Where(m => listings.ContainsKey(m.ListingId)).Select(m => listings[m.ListingId]).ToList());
        var items = leads.Select(l => new LeadSummary(
            l.Id, l.Number, l.Name, l.Channel, l.Status, latest.TryGetValue(l.Id, out var text) ? Preview(text) : null, l.LastActivityAt,
            l.OwnerAgentCode is { } owner && consultants.TryGetValue(owner, out var ownerName) ? ownerName : null,
            l.FollowUpOn,
            l.AgentAlertStatus == NoAgent && l.Status != LeadStatus.Closed,
            l.Phone,
            matchesByLead.TryGetValue(l.Id, out var found) ? found.Select(f => f.Ref).OfType<string>().Distinct().ToList() : [],
            AreasOf(l, matchesByLead.TryGetValue(l.Id, out var near) ? near.Select(f => f.Location) : []))).ToList();
        return TypedResults.Ok(new LeadsOverview(new LeadCounts(Count(LeadStatus.New), Count(LeadStatus.Waiting), Count(LeadStatus.Closed)), items));
    }

    /// <summary>The areas a lead can be found by: what it asked for, and where its matched properties are.</summary>
    private static List<string> AreasOf(Lead lead, IEnumerable<string?> matchLocations)
    {
        var wants = lead.WantsJson is null ? null : JsonSerializer.Deserialize<LeadWants>(lead.WantsJson, JsonDefaults.Options);
        return matchLocations.Prepend(wants?.Area).OfType<string>().Where(a => a.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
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

        if (errors.Count == 0 && name is null && phone is null && message is null)
        {
            errors["phone"] = [LeadErrorCodes.LeadEmpty];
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
            OwnerUserId = tenant.UserId,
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
        if (errors.Count == 0 && name is null && phone is null && note is null
            && !await assistant.LeadMessages.AnyAsync(m => m.LeadId == id, cancellationToken))
        {
            errors["phone"] = [LeadErrorCodes.LeadEmpty];
        }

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

    /// <summary>Staff answer a WhatsApp lead from here: the message is sent by the worker and the lead is marked as taken over, so BaytReel stays silent.</summary>
    private static async Task<Results<Ok<LeadResponse>, ValidationProblem, ProblemHttpResult>> SendWhatsApp(
        Guid id,
        SendWhatsAppRequest request,
        AssistantDbContext assistant,
        IPropertySearchService search,
        AutoReplies autoReplies,
        CoreDbContext core,
        AuditLog audit,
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

        if (lead.Phone is null)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, LeadErrorCodes.NotWhatsApp, "This lead has no phone number.");
        }

        if (lead.OptedOut)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, LeadErrorCodes.OptedOut, "This lead asked to stop receiving messages.");
        }

        var now = time.GetUtcNow();
        var lastFromLead = await SendWhatsAppHandler.LastWrittenAsync(assistant, lead.Id, cancellationToken);
        var windowOpen = lastFromLead is { } last && now - last <= SendWhatsAppHandler.Window;
        var added = NewMessage(lead, MessageSide.Team, text, tenant, now);
        if (windowOpen)
        {
            // A normal reply: a person answers, so BaytReel stays silent from here.
            lead.HandedOff = true;
            lead.HandOffReason = "staff";
        }
        else
        {
            // The lead has not written to us in 24 hours (or ever): only the approved template can start the chat, and only
            // with the lead's agreement. The Assistant then takes over when the lead answers.
            if (text.Length > SendWhatsAppHandler.TemplateTextMaxLength)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["text"] = [ValidationCodes.TooLong] });
            }

            if (lead.WhatsAppConsentAt is null && request.Consent != true)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["consent"] = [ValidationCodes.Required] });
            }

            if (!await assistant.WhatsAppAccounts.AnyAsync(cancellationToken) && !await assistant.ZernioAccounts.AnyAsync(cancellationToken))
            {
                return Problems.WithCode(StatusCodes.Status409Conflict, LeadErrorCodes.WhatsAppNotConnected, "WhatsApp isn't connected for this agency.");
            }

            added.IsTemplate = true;
            lead.Channel = LeadChannel.Whatsapp;
            lead.WhatsAppConsentAt ??= now;
            lead.WhatsAppConsentByUserId ??= tenant.UserId;
            if (lead.HandOffReason == "staff")
            {
                lead.HandedOff = false;
                lead.HandOffReason = null;
            }
        }

        assistant.LeadMessages.Add(added);
        lead.OwnerUserId ??= tenant.UserId;
        lead.LastActivityAt = now;
        lead.UpdatedAt = now;
        await using (var transaction = await core.BeginSharedTransactionAsync(assistant, cancellationToken))
        {
            audit.Record(core, added.IsTemplate ? "assistant.whatsapp_first_message_sent" : "assistant.whatsapp_sent", "lead", lead.Id.ToString());
            await assistant.SaveChangesAsync(cancellationToken);
            await core.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        await autoReplies.EnqueueSendAsync(added, cancellationToken);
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

    /// <summary>
    /// Staff send a lead to a consultant by hand (any lead, also a call or one with no REF; again to re-route): the consultant becomes
    /// the lead's owner and is told on WhatsApp like any other
    /// (job <c>assistant.agent_alert</c>), and the lead shows as alerted to that agent while the message goes out.
    /// </summary>
    private static async Task<Results<Ok<LeadResponse>, ValidationProblem, ProblemHttpResult>> AssignAgent(
        Guid id,
        AssignAgentRequest request,
        AssistantDbContext assistant,
        CoreDbContext core,
        IPropertySearchService search,
        IJobQueue jobs,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var lead = await assistant.Leads.SingleOrDefaultAsync(l => l.Id == id, cancellationToken);
        if (lead is null)
        {
            return Problems.NotFound();
        }

        var profile = await core.AgencyProfiles.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var agent = (profile?.Agents() ?? []).FirstOrDefault(a => string.Equals(a.Code, request.Code?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (agent is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["code"] = [ValidationCodes.NotAllowed] });
        }

        var note = Clean(request.Note);
        if (note is { Length: > AgentNoteMaxLength })
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["note"] = [ValidationCodes.TooLong] });
        }

        var now = time.GetUtcNow();
        var wants = lead.WantsJson is null ? null : JsonSerializer.Deserialize<LeadWants>(lead.WantsJson, JsonDefaults.Options);
        lead.HandedOff = true;
        lead.HandOffReason ??= "staff";
        lead.Status = lead.Status == LeadStatus.Closed ? LeadStatus.Closed : LeadStatus.Waiting;
        lead.OwnerAgentCode = agent.Code;
        lead.AgentAlertStatus = "pending";
        lead.AgentAlertName = AgentAlertHandler.One(agent.Name ?? agent.Code, 60);
        lead.AgentAlertAt = now;
        lead.UpdatedAt = now;
        await using (var transaction = await core.BeginSharedTransactionAsync(assistant, cancellationToken))
        {
            await assistant.SaveChangesAsync(cancellationToken);
            audit.Record(core, "assistant.lead_agent_assigned", "lead", lead.Id.ToString(), after: new { Agent = agent.Code });
            await core.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        await jobs.EnqueueAsync(
            new AgentAlert(lead.Id, lead.HandOffReason is "visit" or "person" or "negotiation" ? lead.HandOffReason : "other", agent.Code, null, AgentAlertHandler.Describe(wants), note),
            new EnqueueOptions { IdempotencyKey = $"assistant-agent-alert:{lead.Id:N}:{agent.Code.ToUpperInvariant()}:{now.UtcTicks}", Priority = JobPriority.Interactive },
            cancellationToken);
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
            lead.Id, lead.Number, lead.Name, lead.Phone, lead.Channel, lead.Status, lead.Note, lead.OwnerAgentCode, lead.FollowUpOn,
            messages.Select(m => new LeadMessageResponse(m.Id, m.Side, m.Text, m.CreatedAt, m.Automated, m.SendError, m.Transcribed, m.NewSession)).ToList(),
            new LeadSearch(lead.SearchState, lead.SearchError, wants, matches, new LeadDraft(lead.DraftText, lead.DraftError)),
            lead.CreatedAt, lead.LastActivityAt, lead.HandedOff, lead.OptedOut,
            lead.Channel == LeadChannel.Whatsapp && lead.Phone is not null && messages.LastOrDefault(m => m.Side == MessageSide.Lead && m.CreatedByUserId == null) is { } lastFromLead
                ? lastFromLead.CreatedAt + SendWhatsAppHandler.Window
                : null,
            await StoppedReasonAsync(lead, messages, assistant, cancellationToken),
            lead.PreviousLeadId, lead.AgentAlertAt, lead.AgentAlertStatus, lead.AgentAlertName, lead.HandOffReason, lead.WhatsAppConsentAt is not null);
    }

    /// <summary>
    /// Why the Assistant is not answering this lead on its own, in one code staff can read: the lead opted out, a message
    /// could not be sent, the Assistant handed over (and why), the search failed, or the automatic reply is switched off.
    /// Null while it is still answering. (Whether the 24-hour window has passed is shown from <c>WindowClosesAt</c>.)
    /// </summary>
    private static async Task<string?> StoppedReasonAsync(Lead lead, List<LeadMessage> messages, AssistantDbContext assistant, CancellationToken cancellationToken)
    {
        if (lead.Channel != LeadChannel.Whatsapp)
        {
            return null;
        }

        if (lead.OptedOut)
        {
            return "opted_out";
        }

        if (messages.LastOrDefault(m => m.Side == MessageSide.Team && m.Automated) is { SendError: not null })
        {
            return "send_failed";
        }

        if (lead.HandedOff)
        {
            return $"handed_off_{lead.HandOffReason ?? "other"}";
        }

        if (lead.SearchState == LeadSearchState.Failed)
        {
            return lead.SearchError == "budget_exceeded" ? "search_budget" : "search_failed";
        }

        return null;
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
