using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BaytReel.Core.Listings;
using BaytReel.Core.Verticals;

namespace BaytReel.Core.Checks;

/// <summary>Listings that look like the same item; <see cref="Key"/> changes when the members do.</summary>
public sealed record DuplicateGroup(string Key, IReadOnlyList<Guid> ListingIds, IReadOnlyList<string> Reasons);

/// <summary>
/// Finds active listings that are probably the same item listed more than once (architecture §4.8),
/// for any vertical. Two listings pair up when nothing they both state disagrees (deal type, the
/// vertical's <see cref="VerticalDefinition.DuplicateMatchAttributes"/>, size) and either
/// <list type="bullet">
/// <item>their facts agree: same location and category, prices within <see cref="CheckOptions.DuplicatePriceTolerance"/>,
/// sizes within <see cref="CheckOptions.DuplicateSizeTolerance"/> and at least one matching attribute, unless both
/// describe themselves in their own words (different descriptions once the agency's stock sentences are set aside)
/// and share no photo: in a busy area, two 2-bedroom flats at the same rent are often two flats;</item>
/// <item>they share two or more photos that aren't template images; or</item>
/// <item>they have the same description.</item>
/// </list>
/// Pairs join into groups; listings with the same REF are left to the duplicate REF check. A person
/// picks which one to keep: nothing is removed by this.
/// </summary>
public static partial class NearDuplicates
{
    public const string Facts = "facts";
    public const string Photos = "photos";
    public const string Text = "text";

    /// <summary>Descriptions shorter than this ("Call for details") say nothing about identity.</summary>
    private const int MinDescriptionLength = 80;

    public static Dictionary<Guid, DuplicateGroup> Find(IReadOnlyList<Listing> active, VerticalRegistry verticals, CheckOptions options)
    {
        var candidates = active.Where(l => verticals.Exists(l.Vertical) && l.DealType is not null).ToList();
        var index = candidates.Select((l, i) => (l, i)).ToDictionary(x => x.l.Id, x => x.i);
        var parent = Enumerable.Range(0, candidates.Count).ToArray();
        var reasons = new Dictionary<(int, int), HashSet<string>>();

        void Pair(int a, int b, string reason)
        {
            if (a == b || !Compatible(candidates[a], candidates[b], verticals.Get(candidates[a].Vertical), options))
            {
                return;
            }

            var key = a < b ? (a, b) : (b, a);
            if (!reasons.TryGetValue(key, out var set))
            {
                reasons[key] = set = [];
            }

            set.Add(reason);
            parent[Root(parent, a)] = Root(parent, b);
        }

        var own = OwnPhrases(candidates);

        // Facts: within a comparison group, sorted by price so only near prices are compared.
        foreach (var block in candidates.Select((l, i) => (l, i)).Where(x => x.l.PriceAmount > 0)
                     .GroupBy(x => $"{x.l.Vertical}|{CheckContext.GroupKey(x.l)}"))
        {
            var sorted = block.OrderBy(x => x.l.PriceAmount).ToList();
            for (var i = 0; i < sorted.Count; i++)
            {
                for (var j = i + 1; j < sorted.Count; j++)
                {
                    var (a, b) = (sorted[i].l, sorted[j].l);
                    if (b.PriceAmount!.Value - a.PriceAmount!.Value > options.DuplicatePriceTolerance * b.PriceAmount.Value)
                    {
                        break;
                    }

                    if (FactsAgree(a, b, verticals.Get(a.Vertical), options) && !OwnDescriptions(own[sorted[i].i], own[sorted[j].i], a, b))
                    {
                        Pair(sorted[i].i, sorted[j].i, Facts);
                    }
                }
            }
        }

        // Photos: the same image file on two listings, unless many listings use it (a logo or template).
        var photoUse = new Dictionary<string, List<int>>();
        for (var i = 0; i < candidates.Count; i++)
        {
            foreach (var key in candidates[i].Photos.Select(p => PhotoIdentity(p.SourceUrl)).OfType<string>().Distinct())
            {
                Add(photoUse, key, i);
            }
        }

        var shared = new Dictionary<(int, int), int>();
        foreach (var users in photoUse.Values.Where(u => u.Count >= 2 && u.Count < options.SharedCoverMinListings))
        {
            for (var x = 0; x < users.Count; x++)
            {
                for (var y = x + 1; y < users.Count; y++)
                {
                    var key = (users[x], users[y]);
                    shared[key] = shared.GetValueOrDefault(key) + 1;
                }
            }
        }

        foreach (var ((a, b), count) in shared.Where(s => s.Value >= 2))
        {
            Pair(a, b, Photos);
        }

        // Text: the same description, ignoring case, spacing and punctuation.
        var texts = new Dictionary<string, List<int>>();
        for (var i = 0; i < candidates.Count; i++)
        {
            if (Normalize(candidates[i].Description) is { Length: >= MinDescriptionLength } text)
            {
                Add(texts, $"{candidates[i].Vertical}|{text}", i);
            }
        }

        foreach (var users in texts.Values.Where(u => u.Count >= 2 && u.Count <= options.DuplicateMaxGroupSize))
        {
            for (var x = 1; x < users.Count; x++)
            {
                Pair(users[0], users[x], Text);
            }
        }

        var groups = new Dictionary<Guid, DuplicateGroup>();
        foreach (var members in Enumerable.Range(0, candidates.Count).GroupBy(i => Root(parent, i)).Where(g => g.Count() >= 2))
        {
            var list = members.ToList();
            if (list.Count > options.DuplicateMaxGroupSize)
            {
                continue;
            }

            var ids = list.Select(i => candidates[i].Id).Order().ToList();
            var why = reasons.Where(r => list.Contains(r.Key.Item1)).SelectMany(r => r.Value).Distinct().Order(StringComparer.Ordinal).ToList();
            var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(',', ids))))[..32];
            var group = new DuplicateGroup(key, ids, why);
            foreach (var id in ids)
            {
                groups[id] = group;
            }
        }

        return groups;

        static void Add(Dictionary<string, List<int>> map, string key, int i)
        {
            if (!map.TryGetValue(key, out var list))
            {
                map[key] = list = [];
            }

            list.Add(i);
        }
    }

    /// <summary>
    /// Each listing's description as three-word phrases, leaving out lines that three or more listings share (the
    /// agency's stock sentences: "Achrafieh is a desirable location…", "Contact us for more details").
    /// </summary>
    private static List<HashSet<string>> OwnPhrases(List<Listing> listings)
    {
        var lines = listings.Select(l => (l.Description ?? "").Split('\n')
            .Select(Normalize).OfType<string>().Where(t => t.Length > 0).Distinct().ToList()).ToList();
        var stock = lines.SelectMany(l => l).GroupBy(t => t).Where(g => g.Count() >= 3).Select(g => g.Key).ToHashSet();
        return lines.Select(l =>
        {
            var words = string.Join(' ', l.Where(t => !stock.Contains(t))).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return Enumerable.Range(0, Math.Max(0, words.Length - 2)).Select(k => $"{words[k]} {words[k + 1]} {words[k + 2]}").ToHashSet();
        }).ToList();
    }

    /// <summary>
    /// Both have a description of their own and they share under 60% of the shorter one's phrases, and no photo.
    /// A listing posted twice keeps its text; two units the same agent wrote up share wording, not most of it.
    /// </summary>
    private static bool OwnDescriptions(HashSet<string> x, HashSet<string> y, Listing a, Listing b)
    {
        if (x.Count < 10 || y.Count < 10 || x.Count(y.Contains) * 10 >= Math.Min(x.Count, y.Count) * 6)
        {
            return false;
        }

        var photos = a.Photos.Select(p => PhotoIdentity(p.SourceUrl)).OfType<string>().ToHashSet();
        return !b.Photos.Any(p => PhotoIdentity(p.SourceUrl) is { } key && photos.Contains(key));
    }

    /// <summary>Nothing both listings state disagrees: deal type, REF, the match attributes and size.</summary>
    private static bool Compatible(Listing a, Listing b, VerticalDefinition vertical, CheckOptions options)
    {
        if (a.Vertical != b.Vertical || a.DealType != b.DealType || (a.Ref is not null && a.Ref == b.Ref))
        {
            return false;
        }

        foreach (var name in vertical.DuplicateMatchAttributes)
        {
            if (Value(a, name) is { } x && Value(b, name) is { } y && x != y && !vertical.Consistent(name, x, y))
            {
                return false;
            }
        }

        return vertical.SizeAttribute is not { } size || Number(a, size) is not { } sa || Number(b, size) is not { } sb
            || Close(sa, sb, options.DuplicateSizeTolerance);
    }

    /// <summary>Sizes both known and close, and at least one match attribute both known (equality is checked by <see cref="Compatible"/>).</summary>
    private static bool FactsAgree(Listing a, Listing b, VerticalDefinition vertical, CheckOptions options) =>
        vertical.SizeAttribute is { } size && Number(a, size) is { } sa && Number(b, size) is { } sb
        && Close(sa, sb, options.DuplicateSizeTolerance)
        && vertical.DuplicateMatchAttributes.Any(n => Value(a, n) is not null && Value(b, n) is not null);

    private static bool Close(double a, double b, double tolerance) => Math.Abs(a - b) <= tolerance * Math.Max(a, b);

    private static string? Value(Listing l, string name) =>
        l.Attributes.TryGetValue(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString()?.Trim().ToLowerInvariant(),
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True or JsonValueKind.False => v.GetRawText(),
            _ => null,
        } : null;

    private static double? Number(Listing l, string name) =>
        l.Attributes.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) && n > 0 ? n : null;

    /// <summary>Host and path of a photo, lowercased, without query; null for anything that isn't a web address.</summary>
    internal static string? PhotoIdentity(string? url) =>
        url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? (uri.Host + uri.AbsolutePath).ToLowerInvariant()
            : null;

    internal static string? Normalize(string? text) =>
        text is null ? null : Space().Replace(NotWord().Replace(text.ToLower(CultureInfo.InvariantCulture), " "), " ").Trim();

    private static int Root(int[] parent, int i)
    {
        while (parent[i] != i)
        {
            parent[i] = parent[parent[i]];
            i = parent[i];
        }

        return i;
    }

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NotWord();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();
}

/// <summary>
/// Raises a finding on each listing of a near-duplicate group (see <see cref="NearDuplicates"/>). It
/// names no field: the reviewer opens the group and picks which listing to keep, or says they differ.
/// </summary>
public sealed class NearDuplicateRule(string vertical) : IListingRule
{
    public const string RuleCode = "near_duplicate";

    public string Code => RuleCode;

    public int Version => 1;

    public string Vertical => vertical;

    public IEnumerable<FindingDraft> Check(Listing listing, CheckContext context)
    {
        if (!context.DuplicateGroups.TryGetValue(listing.Id, out var group))
        {
            yield break;
        }

        yield return new FindingDraft(FindingKind.Likely, FindingSeverity.Serious)
        {
            Key = group.Key,
            Params = new()
            {
                ["group"] = group.Key,
                ["count"] = group.ListingIds.Count.ToString(CultureInfo.InvariantCulture),
                ["reasons"] = string.Join(',', group.Reasons),
            },
            Evidence = new()
            {
                ["listings"] = JsonSerializer.SerializeToElement(group.ListingIds.Where(id => id != listing.Id).ToList()),
            },
        };
    }
}
