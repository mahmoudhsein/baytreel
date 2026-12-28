using System.Text.Json;
using System.Text.Json.Nodes;
using BaytReel.Assistant.Data;
using BaytReel.Core.Ai;
using BaytReel.Core.Common;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Assistant.Leads;

/// <summary>Bounded, session-local context for one understanding call. The checkpoint is stored alongside the existing
/// criteria in wants_json; older rows and API readers of LeadWants stay compatible.</summary>
internal sealed record ConversationContext(LeadWants? Earlier, string? Language, Guid? ProcessedMessageId, IReadOnlyList<LeadMessage> History, IReadOnlyList<LeadMessage> Pending, DateTimeOffset? ResultSetStartedAt = null)
{
    private const int MaxMessages = 16;
    private const int MaxHistoryMessageChars = 500;

    public static Guid? Checkpoint(string? json)
    {
        if (json is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("_processedMessageId", out var value) && value.TryGetGuid(out var id) ? id : null;
    }

    public static string? StoredLanguage(string? json)
    {
        if (json is null) return null;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("_language", out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
    }

    // Stored separately from LeadWants so that a detail/thanks turn does not reset the active result set.
    private static DateTimeOffset? StoredResultSetStart(string? json)
    {
        if (json is null) return null;
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("_resultSetStartedAt", out var value)
            && value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var start)
            ? start : null;
    }

    public static async Task<ConversationContext> ReadAsync(AssistantDbContext db, Lead lead, LeadMessage message, CancellationToken cancellationToken)
    {
        var cutoff = message.CreatedAt - FindMatchesHandler.ConversationWindow;
        var recent = await db.LeadMessages.AsNoTracking()
            .Where(m => m.LeadId == lead.Id && m.CreatedAt >= cutoff
                && (m.CreatedAt < message.CreatedAt || (m.CreatedAt == message.CreatedAt && m.Id.CompareTo(message.Id) <= 0)))
            .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).Take(MaxMessages).ToListAsync(cancellationToken);
        recent.Reverse();
        var start = recent.FindLastIndex(m => m.NewSession);
        if (start > 0)
        {
            recent = recent.Skip(start).ToList();
        }

        // The previous request expires after a quiet period, including manually logged leads.
        var previous = recent.LastOrDefault(m => m.Side == MessageSide.Lead && m.Id != message.Id);
        var json = message.NewSession || previous is null ? null : lead.WantsJson;
        var earlier = json is null ? null : JsonSerializer.Deserialize<LeadWants>(json, JsonDefaults.Options);
        var language = StoredLanguage(json);

        var checkpoint = Checkpoint(json);
        // Existing records do not have a checkpoint. Use the last team response as a migration-safe boundary.
        var boundary = checkpoint is { } id ? recent.FindIndex(m => m.Id == id) : -1;
        if (boundary < 0)
        {
            boundary = recent.FindLastIndex(m => m.Side == MessageSide.Team);
        }
        var pending = recent.Skip(boundary + 1).Where(m => m.Side == MessageSide.Lead).ToList();
        if (!pending.Any(m => m.Id == message.Id))
        {
            pending = [message]; // explicit retry of the latest request
        }

        return new(earlier, language, checkpoint, recent, pending, StoredResultSetStart(json));
    }

    public IReadOnlyList<AiData> Data(string request) =>
    [
        new("lead_request", request),
        new("current_criteria", JsonSerializer.Serialize(Earlier, JsonDefaults.Options)),
        new("conversation_history", JsonSerializer.Serialize(History.Where(m => m.Side == MessageSide.Lead || m.Automated)
            .Select(m => new { role = m.Side == MessageSide.Lead ? "lead" : "assistant", text = Bounded(m.Text) }))),
        new("pending_lead_messages", JsonSerializer.Serialize(Pending.Select(m => Bounded(m.Text)))),
        new("previous_language", Language ?? "unknown"),
    ];

    public string Save(LeadWants wants, Guid messageId, string? language)
    {
        var json = JsonSerializer.SerializeToNode(wants, JsonDefaults.Options)!.AsObject();
        json["_processedMessageId"] = messageId.ToString();
        json["_language"] = language;
        if (ResultSetStartedAt is { } start) json["_resultSetStartedAt"] = start.ToString("O");
        return json.ToJsonString(JsonDefaults.Options);
    }

    public string ReplyLanguage(string? detected, string text)
    {
        // Old sessions used "arabic" for both scripts. Recover the prior script from the last meaningful lead message.
        var prior = Language;
        if (prior == "arabic")
        {
            var previous = History.Where(m => m.Side == MessageSide.Lead && m.Id != Pending.Last().Id)
                .LastOrDefault(m => !global::BaytReel.Assistant.Leads.ReplyLanguage.IsNeutral(m.Text));
            // Mixed Arabic-script requests may contain more Latin property words than Arabic letters. They are
            // not legacy Arabizi sessions merely because Arabic is not the majority script.
            if (previous is not null && !global::BaytReel.Assistant.Leads.ReplyLanguage.HasArabic(previous.Text)
                && global::BaytReel.Assistant.Leads.ReplyLanguage.Resolve("arabic", previous.Text, null) == ReplyLocale.Arabizi)
                prior = "arabizi";
        }

        // If the latest fragment is just a number, use the meaningful pending fragment before it.
        var current = global::BaytReel.Assistant.Leads.ReplyLanguage.IsNeutral(text)
            ? Pending.LastOrDefault(m => !global::BaytReel.Assistant.Leads.ReplyLanguage.IsNeutral(m.Text))?.Text ?? text
            : text;
        return global::BaytReel.Assistant.Leads.ReplyLanguage.Resolve(detected, current, prior).Code();
    }

    private static string Bounded(string text) => text.Length <= MaxHistoryMessageChars ? text : text[..MaxHistoryMessageChars];
}
