using System.Text.RegularExpressions;
using BaytReel.Assistant.Data;
using BaytReel.Assistant.Settings;
using BaytReel.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Assistant.Leads;

/// <summary>
/// Chooses who follows a lead up (docs/assistant-plan.md, step 5), by the agency's own rules in this order: the agent whose
/// code is in the REF the lead mentions or was shown, the person covering the lead's area, then (when switched on) the team
/// member with the fewest open leads. No rule fitting means no owner: the lead waits in the shared list.
/// </summary>
public sealed class LeadRouter(AssistantDbContext assistant, CoreDbContext core)
{
    /// <summary>
    /// For now a lead goes only to the agent whose code is in the REF; no code means no owner (the shared list).
    /// Set to true to bring back area rules and "share the rest evenly" (the saved settings are kept untouched, and the
    /// Assistant settings page has a matching flag, <c>EXTRA_ROUTING</c>).
    /// </summary>
    public const bool ExtraRouting = false;

    public async Task<Guid?> OwnerForAsync(LeadWants? wants, string? requestText, string? shownRef, CancellationToken cancellationToken)
    {
        var settings = await SettingsStore.GetAsync(assistant, cancellationToken);
        var team = await core.Memberships.AsNoTracking().Select(m => m.UserId).ToListAsync(cancellationToken);

        var codes = SettingsStore.AgentCodes(settings);
        if (codes.Count > 0)
        {
            var pattern = await core.AgencyProfiles.AsNoTracking().Select(p => p.RefPattern).SingleOrDefaultAsync(cancellationToken);
            foreach (var reference in References(requestText).Append(shownRef).OfType<string>())
            {
                if (AgentCode(pattern, reference) is { } code && codes.TryGetValue(code, out var user) && team.Contains(user))
                {
                    return user;
                }
            }
        }

        if (ExtraRouting && wants?.Area is { Length: > 0 } area)
        {
            var rule = SettingsStore.AreaRules(settings).FirstOrDefault(r =>
                team.Contains(r.UserId) && (area.Contains(r.Area, StringComparison.OrdinalIgnoreCase) || r.Area.Contains(area, StringComparison.OrdinalIgnoreCase)));
            if (rule is not null)
            {
                return rule.UserId;
            }
        }

        if (ExtraRouting && settings.RoundRobin && team.Count > 0)
        {
            var open = await assistant.Leads.AsNoTracking().Where(l => l.Status != LeadStatus.Closed && l.OwnerUserId != null)
                .GroupBy(l => l.OwnerUserId!.Value).Select(g => new { User = g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
            return team.OrderBy(u => open.FirstOrDefault(o => o.User == u)?.Count ?? 0).ThenBy(u => u).First();
        }

        return null;
    }

    /// <summary>
    /// The REF a lead's request or the shown listing carries, and the code of the listed agent it names (null when the REF has no
    /// agent code, or the agency hasn't listed that agent). Used to find who to alert on WhatsApp.
    /// </summary>
    public async Task<(string? Code, string? Reference)> AgentForAsync(string? requestText, string? shownRef, CancellationToken cancellationToken)
    {
        var references = References(requestText).Append(shownRef?.Replace("-", string.Empty).ToUpperInvariant()).OfType<string>().ToList();
        var settings = await SettingsStore.GetAsync(assistant, cancellationToken);
        var listed = SettingsStore.Agents(settings).Select(a => a.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pattern = listed.Count == 0
            ? null
            : await core.AgencyProfiles.AsNoTracking().Select(p => p.RefPattern).SingleOrDefaultAsync(cancellationToken);
        foreach (var reference in references)
        {
            if (AgentCode(pattern, reference) is { } code && listed.Contains(code))
            {
                return (code.ToUpperInvariant(), reference);
            }
        }

        return (null, references.FirstOrDefault());
    }

    /// <summary>The agent code in a REF, by the agency's REF pattern (its <c>agent</c> group); null when the pattern has none or the REF doesn't fit.</summary>
    public static string? AgentCode(string? pattern, string reference)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return null;
        }

        try
        {
            var match = Regex.Match(reference.Trim().ToUpperInvariant(), pattern, RegexOptions.None, TimeSpan.FromMilliseconds(250));
            return match.Success && match.Groups["agent"] is { Success: true } group ? group.Value.ToUpperInvariant() : null;
        }
        catch (Exception e) when (e is RegexMatchTimeoutException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Words in the text that look like REFs (letters then digits), uppercased.</summary>
    public static IEnumerable<string> References(string? text) =>
        text is null ? [] : Regex.Matches(text.ToUpperInvariant(), @"(?<![A-Z0-9])[A-Z]{1,4}-?\d{3,}(?![A-Z0-9])").Select(m => m.Value.Replace("-", string.Empty));
}
