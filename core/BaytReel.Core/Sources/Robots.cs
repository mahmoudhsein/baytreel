namespace BaytReel.Core.Sources;

/// <summary>
/// The rules of robots.txt that apply to us: the group for our product token if present, else "*".
/// Longest matching path wins; Allow wins a tie. "*" and "$" in paths are supported.
/// </summary>
public sealed class RobotsRules
{
    private readonly List<(bool Allow, string Path)> _rules;

    private RobotsRules(List<(bool Allow, string Path)> rules) => _rules = rules;

    public static RobotsRules AllowAll { get; } = new([]);

    public static RobotsRules Parse(string text, string productToken)
    {
        var groups = new Dictionary<string, List<(bool, string)>>(StringComparer.OrdinalIgnoreCase);
        var agents = new List<string>();
        var inRules = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Split('#')[0].Trim();
            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (key.Equals("user-agent", StringComparison.OrdinalIgnoreCase))
            {
                if (inRules)
                {
                    agents.Clear();
                    inRules = false;
                }

                agents.Add(value);
                if (!groups.ContainsKey(value))
                {
                    groups[value] = [];
                }
            }
            else if (key.Equals("allow", StringComparison.OrdinalIgnoreCase) || key.Equals("disallow", StringComparison.OrdinalIgnoreCase))
            {
                inRules = true;
                if (value.Length == 0)
                {
                    continue;
                }

                foreach (var agent in agents)
                {
                    groups[agent].Add((key.Equals("allow", StringComparison.OrdinalIgnoreCase), value));
                }
            }
        }

        return new RobotsRules(groups.GetValueOrDefault(productToken) ?? groups.GetValueOrDefault("*") ?? []);
    }

    public bool Allows(string pathAndQuery)
    {
        (bool Allow, int Length) best = (true, -1);
        foreach (var (allow, path) in _rules)
        {
            if (Matches(path, pathAndQuery) && (path.Length > best.Length || (path.Length == best.Length && allow)))
            {
                best = (allow, path.Length);
            }
        }

        return best.Allow;
    }

    private static bool Matches(string pattern, string path)
    {
        var anchored = pattern.EndsWith('$');
        var parts = (anchored ? pattern[..^1] : pattern).Split('*');
        var position = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            var index = i == 0
                ? (path.StartsWith(parts[0], StringComparison.Ordinal) ? 0 : -1)
                : path.IndexOf(parts[i], position, StringComparison.Ordinal);
            if (index < 0)
            {
                return false;
            }

            position = index + parts[i].Length;
        }

        return !anchored || position == path.Length || parts[^1].Length == 0;
    }
}
