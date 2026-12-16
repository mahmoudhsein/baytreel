using BaytReel.Core.Data;
using BaytReel.Core.Features.Agencies;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Fix.Exports;

/// <summary>
/// Reads the agent out of a REF with the agent codes the agency listed on its profile's Agents tab (a REF such as
/// CD143282 belongs to agent CD), for per-agent exports and the review queue's agent filter.
/// Nothing agency-specific in code: no agents listed, no agent split.
/// </summary>
public sealed class AgentRefs
{
    private readonly IReadOnlyList<string> _codes;

    private AgentRefs(IReadOnlyList<string> codes) => _codes = codes;

    public static readonly AgentRefs None = new([]);

    /// <summary>Whether the agency has listed any agents.</summary>
    public bool NamesAgents => _codes.Count > 0;

    public static async Task<AgentRefs> ForAgencyAsync(CoreDbContext core, CancellationToken cancellationToken)
    {
        var profile = await core.AgencyProfiles.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        return From(profile?.Agents().Select(a => a.Code) ?? []);
    }

    public static AgentRefs From(IEnumerable<string> codes)
    {
        var list = codes.Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
        return list.Count == 0 ? None : new AgentRefs(list);
    }

    /// <summary>The agent part of a REF ("CD" in CD143282), uppercase; null when the REF starts with no listed agent's code.</summary>
    public string? AgentOf(string? reference) => AgentRef.CodeOf(reference, _codes);
}
