using System.Text.Json;
using BaytReel.Assistant.Data;
using BaytReel.Core.Common;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Assistant.Settings;

/// <summary>Reads an agency's Assistant settings, and the JSON parts of them.</summary>
public static class SettingsStore
{
    /// <summary>The agency's settings; the defaults (nothing set) when it has never saved any. Not tracked unless it exists.</summary>
    public static async Task<AssistantSettings> GetAsync(AssistantDbContext assistant, CancellationToken cancellationToken) =>
        await assistant.Settings.SingleOrDefaultAsync(cancellationToken) ?? new AssistantSettings();

    public static IReadOnlyList<AreaRule> AreaRules(AssistantSettings settings) =>
        JsonSerializer.Deserialize<List<AreaRule>>(settings.AreaRulesJson, JsonDefaults.Options) ?? [];
}
