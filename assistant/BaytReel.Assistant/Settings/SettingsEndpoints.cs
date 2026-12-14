using System.Text.Json;
using BaytReel.Assistant.Data;
using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Assistant.Settings;

/// <param name="ReplyLanguage">"auto", "ar" or "en".</param>
/// <param name="OfficeHours">One entry per weekday (mon..sun); a day left out, or with no times, is closed. Empty means always open.</param>
/// <param name="AgentCodes">Agent code in the REF to the team member (user id).</param>
public sealed record SettingsResponse(
    string? Greeting,
    string? Signoff,
    string ReplyLanguage,
    IReadOnlyList<OfficeDay> OfficeHours,
    string? OutOfHoursEn,
    string? OutOfHoursAr,
    string? HandoffEn,
    string? HandoffAr,
    bool AutoReply,
    IReadOnlyDictionary<string, Guid> AgentCodes,
    IReadOnlyList<AreaRule> AreaRules,
    bool RoundRobin,
    string? AssistantName = null,
    IReadOnlyList<AgentContact>? Agents = null,
    string? AlertPhone = null,
    bool AlertPhoneOptedOut = false);

/// <summary>The whole settings; anything left out is cleared, so send them all.</summary>
public sealed record UpdateSettingsRequest(
    string? Greeting,
    string? Signoff,
    string? ReplyLanguage,
    IReadOnlyList<OfficeDay>? OfficeHours,
    string? OutOfHoursEn,
    string? OutOfHoursAr,
    string? HandoffEn,
    string? HandoffAr,
    bool? AutoReply,
    IReadOnlyDictionary<string, Guid>? AgentCodes,
    IReadOnlyList<AreaRule>? AreaRules,
    bool? RoundRobin,
    string? AssistantName = null,
    IReadOnlyList<AgentContact>? Agents = null,
    string? AlertPhone = null);

/// <summary>Assistant settings (docs/assistant-plan.md, step 5). Changes go to the audit log.</summary>
public static class SettingsEndpoints
{
    private const int MaxRules = 100;

    public static IEndpointRouteBuilder MapSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/assistant/settings").WithTags("Assistant").RequireAgency().RequireProduct(Product.Assistant);
        group.MapGet("", Get).WithName("AssistantSettings");
        group.MapPut("", Update).RequireAgency(MemberRole.Staff).WithName("AssistantUpdateSettings");
        return app;
    }

    private static async Task<Ok<SettingsResponse>> Get(AssistantDbContext assistant, CancellationToken cancellationToken) =>
        TypedResults.Ok(ToResponse(await SettingsStore.GetAsync(assistant, cancellationToken)));

    private static SettingsResponse ToResponse(AssistantSettings s) => new(
        s.Greeting, s.Signoff, s.ReplyLanguage, SettingsStore.OfficeHours(s), s.OutOfHoursEn, s.OutOfHoursAr, s.HandoffEn, s.HandoffAr,
        s.AutoReply, SettingsStore.AgentCodes(s), SettingsStore.AreaRules(s), s.RoundRobin, s.AssistantName,
        SettingsStore.Agents(s), s.AlertPhone, s.AlertPhoneOptedOut);

    private static async Task<Results<Ok<SettingsResponse>, ValidationProblem>> Update(
        UpdateSettingsRequest request, AssistantDbContext assistant, CoreDbContext core, AuditLog audit, TimeProvider time, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        string? Line(string field, string? value, int max)
        {
            var text = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (text?.Length > max)
            {
                errors[field] = [ValidationCodes.TooLong];
            }

            return text;
        }

        var greeting = Line("greeting", request.Greeting, AssistantSettingsConfiguration.LineMaxLength);
        var signoff = Line("signoff", request.Signoff, AssistantSettingsConfiguration.LineMaxLength);
        var name = Line("assistantName", request.AssistantName, AssistantSettingsConfiguration.NameMaxLength);
        var outEn = Line("outOfHoursEn", request.OutOfHoursEn, AssistantSettingsConfiguration.MessageMaxLength);
        var outAr = Line("outOfHoursAr", request.OutOfHoursAr, AssistantSettingsConfiguration.MessageMaxLength);
        var handEn = Line("handoffEn", request.HandoffEn, AssistantSettingsConfiguration.MessageMaxLength);
        var handAr = Line("handoffAr", request.HandoffAr, AssistantSettingsConfiguration.MessageMaxLength);

        var language = request.ReplyLanguage ?? "auto";
        if (language is not ("auto" or "ar" or "en"))
        {
            errors["replyLanguage"] = [ValidationCodes.Unsupported];
        }

        var hours = new List<OfficeDay>();
        foreach (var day in request.OfficeHours ?? [])
        {
            var valid = SettingsStore.Days.Contains(day.Day)
                && !hours.Any(h => h.Day == day.Day)
                && (day.Open is null) == (day.Close is null)
                && (day.Open is null
                    || (TimeOnly.TryParseExact(day.Open, "HH:mm", out var open) && TimeOnly.TryParseExact(day.Close, "HH:mm", out var close) && open < close));
            if (!valid)
            {
                errors["officeHours"] = [ValidationCodes.Unsupported];
                break;
            }

            hours.Add(day);
        }

        // Only people on this agency's team can be given leads.
        var team = await core.Memberships.AsNoTracking().Select(m => m.UserId).ToListAsync(cancellationToken);
        var codes = new Dictionary<string, Guid>();
        foreach (var (code, user) in request.AgentCodes ?? new Dictionary<string, Guid>())
        {
            var key = code.Trim().ToUpperInvariant();
            if (key.Length is 0 or > 20 || !team.Contains(user) || codes.Count >= MaxRules)
            {
                errors["agentCodes"] = [ValidationCodes.NotAllowed];
                break;
            }

            codes[key] = user;
        }

        // Agents never sign in: the agency lists their REF code and WhatsApp number. Whoever replied STOP stays opted out.
        var storedSettings = await assistant.Settings.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var storedAgents = storedSettings is null ? [] : SettingsStore.Agents(storedSettings);
        var agents = new List<AgentContact>();
        foreach (var agent in request.Agents ?? [])
        {
            var code = agent.Code?.Trim().ToUpperInvariant() ?? string.Empty;
            var agentName = string.IsNullOrWhiteSpace(agent.Name) ? null : agent.Name.Trim();
            if (code.Length is 0 or > 20 || agentName?.Length > AssistantSettingsConfiguration.NameMaxLength || agents.Count >= MaxRules
                || agents.Any(a => a.Code == code))
            {
                errors["agents"] = [ValidationCodes.NotAllowed];
                break;
            }

            if (!PhoneNumberNormalizer.TryNormalize(agent.Phone, "LB", out var agentPhone))
            {
                errors["agents"] = [ValidationCodes.InvalidPhone];
                break;
            }

            agents.Add(new AgentContact(code, agentName, agentPhone, storedAgents.Any(a => a.Phone == agentPhone && a.OptedOut)));
        }

        string? alertPhone = null;
        if (!string.IsNullOrWhiteSpace(request.AlertPhone))
        {
            if (PhoneNumberNormalizer.TryNormalize(request.AlertPhone, "LB", out var normalized))
            {
                alertPhone = normalized;
            }
            else
            {
                errors["alertPhone"] = [ValidationCodes.InvalidPhone];
            }
        }

        var areas = new List<AreaRule>();
        foreach (var rule in request.AreaRules ?? [])
        {
            var area = rule.Area?.Trim() ?? string.Empty;
            if (area.Length is 0 or > 120 || !team.Contains(rule.UserId) || areas.Count >= MaxRules)
            {
                errors["areaRules"] = [ValidationCodes.NotAllowed];
                break;
            }

            areas.Add(new AreaRule(area, rule.UserId));
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var settings = await assistant.Settings.SingleOrDefaultAsync(cancellationToken);
        if (settings is null)
        {
            settings = new AssistantSettings();
            assistant.Settings.Add(settings);
        }

        var before = new { settings.AutoReply, settings.RoundRobin };
        settings.Greeting = greeting;
        settings.Signoff = signoff;
        settings.AssistantName = name;
        settings.ReplyLanguage = language;
        settings.OfficeHoursJson = JsonSerializer.Serialize(hours, JsonDefaults.Options);
        settings.OutOfHoursEn = outEn;
        settings.OutOfHoursAr = outAr;
        settings.HandoffEn = handEn;
        settings.HandoffAr = handAr;
        settings.AutoReply = request.AutoReply ?? false;
        settings.AgentCodesJson = JsonSerializer.Serialize(codes, JsonDefaults.Options);
        settings.AreaRulesJson = JsonSerializer.Serialize(areas, JsonDefaults.Options);
        settings.RoundRobin = request.RoundRobin ?? false;
        settings.AgentsJson = JsonSerializer.Serialize(agents, JsonDefaults.Options);
        settings.AlertPhoneOptedOut = alertPhone is not null && alertPhone == storedSettings?.AlertPhone && storedSettings.AlertPhoneOptedOut;
        settings.AlertPhone = alertPhone;
        settings.UpdatedAt = time.GetUtcNow();
        await using (var transaction = await core.BeginSharedTransactionAsync(assistant, cancellationToken))
        {
            await assistant.SaveChangesAsync(cancellationToken);
            audit.Record(core, "assistant.settings_updated", "assistant_settings", settings.AgencyId.ToString(),
                before: before, after: new { settings.AutoReply, settings.RoundRobin });
            await core.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return TypedResults.Ok(ToResponse(settings));
    }
}
