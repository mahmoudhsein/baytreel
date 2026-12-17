using System.Text.RegularExpressions;
using BaytReel.Assistant.Data;
using BaytReel.Assistant.WhatsApp;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Agencies;
using BaytReel.Core.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BaytReel.Assistant.Leads;

/// <summary>A lead needs a person: tell the agent (job <c>assistant.agent_alert</c>).</summary>
/// <param name="AgentCode">The listed agent the REF names; null when none.</param>
/// <param name="Note">Words staff added when sending the lead by hand; goes after the request.</param>
/// <param name="Request">What the lead wants in a few plain words, built from the understood request (never the lead's own text).</param>
public sealed record AgentAlert(Guid LeadId, string Reason, string? AgentCode, string? Reference, string Request, string? Note = null);

/// <summary>
/// Tells the agent on the lead's REF, on their own WhatsApp number, that a lead needs them (docs/assistant-plan.md, agent alerts).
/// Agents never sign in, and they are outside the 24-hour window, so it is an approved template. With no agent on the REF the lead waits
/// in the list as unassigned until staff pick an agent (<c>POST /api/assistant/leads/{id}/agent</c>). Sent once per lead; an agent who replied STOP is not messaged.
/// Only what the agent needs goes out: the lead's first name or number, a chat link, a few words of the request and the REF.
/// </summary>
public sealed partial class AgentAlertHandler(AssistantDbContext assistant, CoreDbContext core, IMessagingChannel channel, IOptions<WhatsAppOptions> options, TimeProvider time)
    : IJobHandler<AgentAlert>
{
    public const string JobType = "assistant.agent_alert";

    public async Task HandleAsync(AgentAlert payload, JobContext context, CancellationToken cancellationToken)
    {
        // The caller saves the lead right after enqueuing; if this runs first, the job is tried again.
        var lead = await assistant.Leads.SingleOrDefaultAsync(l => l.Id == payload.LeadId, cancellationToken)
            ?? throw new InvalidOperationException("The lead isn't saved yet.");
        if (lead.AgentAlertStatus is "sent")
        {
            return;
        }

        var profile = await core.AgencyProfiles.AsNoTracking().SingleOrDefaultAsync(cancellationToken) ?? new AgencyProfile();
        var agent = payload.AgentCode is null ? null : profile.Agents().FirstOrDefault(a => string.Equals(a.Code, payload.AgentCode, StringComparison.OrdinalIgnoreCase));
        string? to;
        string name;
        bool optedOut;
        if (agent is not null)
        {
            (to, name, optedOut) = (agent.Phone, agent.Name ?? agent.Code, agent.OptedOut);
        }
        else
        {
            await RecordAsync(lead, "no_agent", null, cancellationToken);
            return;
        }

        if (optedOut)
        {
            await RecordAsync(lead, "agent_opted_out", name, cancellationToken);
            return;
        }

        var leadLabel = One(string.IsNullOrWhiteSpace(lead.Name) ? $"Lead {lead.Number}" : lead.Name!, 40);
        var digits = new string((lead.Phone ?? string.Empty).Where(char.IsDigit).ToArray());
        var link = digits.Length > 0 ? $"https://wa.me/{digits}" : "no number";
        string[] values = [leadLabel, link, One(payload.Note is { Length: > 0 } ? $"{payload.Request}. {payload.Note}" : payload.Request, payload.Note is { Length: > 0 } ? 300 : 100), One(payload.Reference ?? "none", 30), ReasonText(payload.Reason)];
        try
        {
            await channel.SendTemplateAsync(to, options.Value.AgentAlertTemplate, options.Value.AgentAlertLanguage, values, cancellationToken);
            await RecordAsync(lead, "sent", name, cancellationToken);
        }
        catch (ChannelSendException e) when (!e.Transient || context.Attempt >= context.MaxAttempts)
        {
            await RecordAsync(lead, e.Code == "not_connected" ? "not_connected" : "failed", name, cancellationToken);
        }
    }

    private async Task RecordAsync(Lead lead, string status, string? name, CancellationToken cancellationToken)
    {
        lead.AgentAlertAt = time.GetUtcNow();
        lead.AgentAlertStatus = status;
        lead.AgentAlertName = name is null ? null : One(name, 60);
        await assistant.SaveChangesAsync(cancellationToken);
    }

    public static string ReasonText(string reason) => reason switch
    {
        "visit" => "wants to arrange a visit",
        "person" => "asked to speak with a person",
        "negotiation" => "wants to talk about the price",
        _ => "needs a person to follow up",
    };

    /// <summary>The request in a few plain words: "Apartment for sale in Achrafieh, 2 bedrooms, up to $300000".</summary>
    public static string Describe(LeadWants? wants)
    {
        if (wants is null)
        {
            return "not clear yet";
        }

        var parts = new List<string>();
        var kind = string.IsNullOrWhiteSpace(wants.Category) ? "Property" : wants.Category!;
        parts.Add(wants.DealType switch { "sale" => $"{kind} for sale", "rent" => $"{kind} for rent", _ => kind });
        if (!string.IsNullOrWhiteSpace(wants.Area))
        {
            parts[0] += $" in {wants.Area}";
        }

        if (wants.Bedrooms is { } beds)
        {
            parts.Add($"{beds} bedrooms");
        }

        if (wants.MaxPrice is { } price)
        {
            parts.Add($"up to ${price}");
        }

        return One(string.Join(", ", parts), 100);
    }

    /// <summary>A template value must be one line, without runs of spaces; this also keeps stray text short.</summary>
    internal static string One(string text, int max)
    {
        var line = Whitespace().Replace(text, " ").Trim();
        if (line.Length > max)
        {
            line = line[..max].TrimEnd();
        }

        return line.Length == 0 ? "-" : line;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
