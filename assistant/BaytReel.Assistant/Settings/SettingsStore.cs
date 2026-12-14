using System.Text.Json;
using BaytReel.Assistant.Data;
using BaytReel.Core.Common;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Assistant.Settings;

/// <summary>Reads an agency's Assistant settings, and the JSON parts of them.</summary>
public static class SettingsStore
{
    public static readonly string[] Days = ["mon", "tue", "wed", "thu", "fri", "sat", "sun"];

    /// <summary>The agency's settings; the defaults (nothing set) when it has never saved any. Not tracked unless it exists.</summary>
    public static async Task<AssistantSettings> GetAsync(AssistantDbContext assistant, CancellationToken cancellationToken) =>
        await assistant.Settings.SingleOrDefaultAsync(cancellationToken) ?? new AssistantSettings();

    public static IReadOnlyList<OfficeDay> OfficeHours(AssistantSettings settings) =>
        JsonSerializer.Deserialize<List<OfficeDay>>(settings.OfficeHoursJson, JsonDefaults.Options) ?? [];

    public static IReadOnlyDictionary<string, Guid> AgentCodes(AssistantSettings settings) =>
        JsonSerializer.Deserialize<Dictionary<string, Guid>>(settings.AgentCodesJson, JsonDefaults.Options) ?? [];

    public static IReadOnlyList<AgentContact> Agents(AssistantSettings settings) =>
        JsonSerializer.Deserialize<List<AgentContact>>(settings.AgentsJson, JsonDefaults.Options) ?? [];

    public static IReadOnlyList<AreaRule> AreaRules(AssistantSettings settings) =>
        JsonSerializer.Deserialize<List<AreaRule>>(settings.AreaRulesJson, JsonDefaults.Options) ?? [];

    /// <summary>Whether the office is open at this moment. Always open when no hours are set.</summary>
    public static bool IsOpen(AssistantSettings settings, DateTimeOffset now)
    {
        var hours = OfficeHours(settings);
        if (hours.Count == 0)
        {
            return true;
        }

        TimeZoneInfo zone;
        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZone);
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            // No tz data on this machine: Lebanon is UTC+2 (UTC+3 in summer); take +2 rather than guess wrong the other way.
            zone = TimeZoneInfo.CreateCustomTimeZone("fallback", TimeSpan.FromHours(2), "fallback", "fallback");
        }

        var local = TimeZoneInfo.ConvertTime(now, zone);
        var day = Days[((int)local.DayOfWeek + 6) % 7];
        var today = hours.FirstOrDefault(h => h.Day == day);
        if (today?.Open is null || today.Close is null
            || !TimeOnly.TryParseExact(today.Open, "HH:mm", out var open) || !TimeOnly.TryParseExact(today.Close, "HH:mm", out var close))
        {
            return false;
        }

        var time = TimeOnly.FromTimeSpan(local.TimeOfDay);
        return time >= open && time < close;
    }
}
