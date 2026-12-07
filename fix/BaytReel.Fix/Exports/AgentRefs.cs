using System.Text.RegularExpressions;
using BaytReel.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Fix.Exports;

/// <summary>
/// Reads the agent out of a REF with the agency's REF pattern (its optional <c>agent</c> group, architecture §4.2),
/// for per-agent exports and the review queue's agent filter. Nothing agency-specific in code: no pattern, no agents.
/// </summary>
public sealed class AgentRefs
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(50);

    private readonly Regex? _pattern;

    private AgentRefs(Regex? pattern) => _pattern = pattern;

    public static readonly AgentRefs None = new(null);

    /// <summary>Whether the pattern has an <c>agent</c> group.</summary>
    public bool NamesAgents => _pattern is not null;

    public static async Task<AgentRefs> ForAgencyAsync(CoreDbContext core, CancellationToken cancellationToken)
    {
        var pattern = await core.AgencyProfiles.AsNoTracking().Select(p => p.RefPattern).FirstOrDefaultAsync(cancellationToken);
        return From(pattern);
    }

    public static AgentRefs From(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return None;
        }

        try
        {
            var regex = new Regex(pattern, RegexOptions.CultureInvariant, Timeout);
            return regex.GetGroupNames().Contains("agent") ? new AgentRefs(regex) : None;
        }
        catch (ArgumentException)
        {
            return None;
        }
    }

    /// <summary>The agent part of a REF ("CD" in CD143282), uppercase; null when the REF doesn't match or names none.</summary>
    public string? AgentOf(string? reference)
    {
        if (_pattern is null || string.IsNullOrEmpty(reference))
        {
            return null;
        }

        try
        {
            var group = _pattern.Match(reference).Groups["agent"];
            return group.Success && group.Value.Length > 0 ? group.Value.ToUpperInvariant() : null;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }
}
