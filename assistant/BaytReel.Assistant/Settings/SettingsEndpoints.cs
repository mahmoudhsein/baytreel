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

public sealed record SettingsResponse(
    string? Greeting,
    string? Signoff,
    string? HandoffEn,
    string? HandoffAr,
    IReadOnlyList<AreaRule> AreaRules,
    bool RoundRobin,
    string? AssistantName = null);

/// <summary>The whole settings; anything left out is cleared, so send them all.</summary>
public sealed record UpdateSettingsRequest(
    string? Greeting,
    string? Signoff,
    string? HandoffEn,
    string? HandoffAr,
    IReadOnlyList<AreaRule>? AreaRules,
    bool? RoundRobin,
    string? AssistantName = null);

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
        s.Greeting, s.Signoff, s.HandoffEn, s.HandoffAr,
        SettingsStore.AreaRules(s), s.RoundRobin, s.AssistantName);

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
        var handEn = Line("handoffEn", request.HandoffEn, AssistantSettingsConfiguration.MessageMaxLength);
        var handAr = Line("handoffAr", request.HandoffAr, AssistantSettingsConfiguration.MessageMaxLength);

        // Only people on this agency's team can be given leads.
        var team = await core.Memberships.AsNoTracking().Select(m => m.UserId).ToListAsync(cancellationToken);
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

        var before = new { settings.RoundRobin };
        settings.Greeting = greeting;
        settings.Signoff = signoff;
        settings.AssistantName = name;
        settings.HandoffEn = handEn;
        settings.HandoffAr = handAr;
        settings.AreaRulesJson = JsonSerializer.Serialize(areas, JsonDefaults.Options);
        settings.RoundRobin = request.RoundRobin ?? false;
        settings.UpdatedAt = time.GetUtcNow();
        await using (var transaction = await core.BeginSharedTransactionAsync(assistant, cancellationToken))
        {
            await assistant.SaveChangesAsync(cancellationToken);
            audit.Record(core, "assistant.settings_updated", "assistant_settings", settings.AgencyId.ToString(),
                before: before, after: new { settings.RoundRobin });
            await core.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return TypedResults.Ok(ToResponse(settings));
    }
}
