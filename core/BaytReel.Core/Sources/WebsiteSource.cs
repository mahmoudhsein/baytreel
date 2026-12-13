using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using BaytReel.Core.Common;
using BaytReel.Core.Listings;
using BaytReel.Core.Verticals.RealEstate;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Sources;

/// <summary>What a source yields: an item, or a page it couldn't read.</summary>
public abstract record SourceRecord;

/// <param name="Raw">The page as fetched, kept 30 days in object storage for debugging.</param>
public sealed record SourceItemRecord(SourceItem Item, byte[]? Raw) : SourceRecord;

public sealed record SourceFailure(string Url, string Code) : SourceRecord;

/// <summary>The source can't be read at all this time (robots.txt unreachable, index gone). The run is incomplete.</summary>
public sealed class SourceFatalException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    public string Code { get; } = code;
}

/// <summary>
/// A kind of listing source (architecture §4.5). Implementations only fetch and map; everything
/// after that (listing store, versions, completeness, checks) is shared in <see cref="SyncRunner"/>.
/// </summary>
public interface IListingSource
{
    ListingSourceKind Kind { get; }

    /// <summary>Checks the source's configuration; returns problem codes (empty when valid).</summary>
    IReadOnlyList<string> Validate(IReadOnlyDictionary<string, JsonElement> config);

    IAsyncEnumerable<SourceRecord> ReadAsync(ListingSource source, CancellationToken cancellationToken);

    /// <summary>
    /// Reads the source, going on from an earlier attempt of the same run: listings in
    /// <see cref="SyncProgress.AlreadyRead"/> are left out (a website doesn't fetch them again).
    /// </summary>
    IAsyncEnumerable<SourceRecord> ReadAsync(ListingSource source, SyncProgress progress, CancellationToken cancellationToken) =>
        SyncProgress.Skip(ReadAsync(source, cancellationToken), progress.AlreadyRead, cancellationToken);
}

/// <summary>How to read one field from a page: CSS selector, optional attribute, optional regex (group 1).</summary>
public sealed record FieldSelector
{
    public required string Selector { get; init; }

    public string? Attribute { get; init; }

    public bool All { get; init; }

    public string? Pattern { get; init; }

    /// <summary>
    /// For details shown as label/value rows that appear only when filled ("Floor 1", "Parking Spaces 2"), so a row's
    /// position changes between listings: the label to look for. <see cref="Selector"/> then finds every row, and the
    /// value is the text of the row that starts with this label, after it. An icon's alt text counts as the row's
    /// label ("bathroom icon"), for features shown as icons that a listing may not have (a shop has no bedrooms).
    /// </summary>
    public string? Label { get; init; }
}

/// <summary>Per-agency configuration of the generic website adapter (stored in <c>listing_sources.config</c>).</summary>
public sealed record WebsiteSourceConfig
{
    public required string BaseUrl { get; init; }

    /// <summary>The agency's domains and its image CDN.</summary>
    public required List<string> AllowedHosts { get; init; }

    public int DelayMs { get; init; } = 1500;

    /// <summary>Preferred discovery: a sitemap (or sitemap index) listing the listing pages.</summary>
    public string? SitemapUrl { get; init; }

    /// <summary>Otherwise index pages; "{page}" is replaced by 1, 2, ... until a page adds no new listing.</summary>
    public List<string> IndexUrls { get; init; } = [];

    public int MaxIndexPages { get; init; } = 1000;

    public int MaxListings { get; init; } = 20_000;

    /// <summary>Listing page URLs; the "id" group (or group 1) is the external id.</summary>
    public required string ListingUrlPattern { get; init; }

    /// <summary>Core fields: ref, dealType, category, title, description, price, location, photos.</summary>
    public Dictionary<string, FieldSelector> Fields { get; init; } = [];

    /// <summary>Vertical attributes by name (bedrooms, size_sqm, ...).</summary>
    public Dictionary<string, FieldSelector> Attributes { get; init; } = [];

    /// <summary>
    /// Fields read from a listing's card on a list page, relative to the card, for what the listing page itself
    /// doesn't show (some sites say Sale or Rent only on the cards). The page's own value wins.
    /// </summary>
    public Dictionary<string, FieldSelector> CardFields { get; init; } = [];

    /// <summary>The site's words for deal types → the vertical's: {"Rental": "rent"}.</summary>
    public Dictionary<string, string> DealTypeMap { get; init; } = [];

    /// <summary>Used when a price shows no currency.</summary>
    public string DefaultCurrency { get; init; } = "USD";

    /// <summary>
    /// The site shows its listings only after JavaScript runs: index and listing pages are opened in a
    /// headless browser (<see cref="IPageRenderer"/>). robots.txt and sitemaps are still fetched plainly.
    /// </summary>
    public bool Render { get; init; }

    /// <summary>
    /// A website source starts with only its address (base URL and host); its first sync works out the
    /// reader map (where listing pages are and how to read them) with <see cref="ReaderMapDetector"/>.
    /// </summary>
    public static bool IsReaderSetUp(IReadOnlyDictionary<string, JsonElement> config) =>
        config.ContainsKey("listingUrlPattern");

    /// <summary>The settings a website source starts with, from the address an admin typed.</summary>
    public static Dictionary<string, JsonElement>? FromAddress(string? address)
    {
        var text = address?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || url.Scheme is not ("https" or "http")
            || !url.IdnHost.Contains('.', StringComparison.Ordinal) || !string.IsNullOrEmpty(url.UserInfo) || !url.IsDefaultPort)
        {
            return null;
        }

        var host = url.IdnHost.ToLowerInvariant();
        var other = host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : "www." + host;
        return new Dictionary<string, JsonElement>
        {
            ["baseUrl"] = JsonSerializer.SerializeToElement($"{url.Scheme}://{host}"),
            ["allowedHosts"] = JsonSerializer.SerializeToElement(new[] { host, other }),
        };
    }

    public static WebsiteSourceConfig From(IReadOnlyDictionary<string, JsonElement> config) =>
        JsonSerializer.Deserialize<WebsiteSourceConfig>(JsonSerializer.Serialize(config, JsonDefaults.Options), JsonDefaults.Options)
        ?? throw new JsonException("Empty website source configuration.");
}

/// <summary>
/// The generic, config-driven website adapter: discovers listing pages from a sitemap or index
/// pages, then reads each page with CSS selectors. Polite: one request at a time with a delay,
/// robots.txt honoured, everything through <see cref="ISafeFetcher"/> (or, for sites that need
/// JavaScript, <see cref="IPageRenderer"/>).
/// </summary>
public sealed partial class WebsiteSource(ISafeFetcher fetcher, IPageRenderer renderer, IOptions<FetcherOptions> fetcherOptions, TimeProvider time) : IListingSource
{
    private static readonly HtmlParser Parser = new();

    /// <summary>Sitemap files read per sync: enough for MaxListings at the usual few dozen listings each.</summary>
    private const int MaxSitemapReads = 2000;

    /// <summary>List pages read between two discovery checkpoints.</summary>
    private const int CheckpointEvery = 10;

    public ListingSourceKind Kind => ListingSourceKind.Website;

    public IReadOnlyList<string> Validate(IReadOnlyDictionary<string, JsonElement> config)
    {
        WebsiteSourceConfig parsed;
        try
        {
            parsed = WebsiteSourceConfig.From(config);
        }
        catch (JsonException)
        {
            return ["invalid_config"];
        }

        var problems = new List<string>();
        if (!Uri.TryCreate(parsed.BaseUrl, UriKind.Absolute, out var baseUrl) || baseUrl.Scheme is not ("https" or "http"))
        {
            problems.Add("invalid_base_url");
        }
        else if (!parsed.AllowedHosts.Contains(baseUrl.IdnHost, StringComparer.OrdinalIgnoreCase))
        {
            problems.Add("base_host_not_allowed");
        }

        if (parsed.SitemapUrl is null && parsed.IndexUrls.Count == 0)
        {
            problems.Add("no_discovery");
        }

        try
        {
            _ = new Regex(parsed.ListingUrlPattern, RegexOptions.None, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException)
        {
            problems.Add("invalid_listing_url_pattern");
        }

        if (parsed.DelayMs < 500)
        {
            problems.Add("delay_too_short");
        }

        return problems;
    }

    public IAsyncEnumerable<SourceRecord> ReadAsync(ListingSource source, CancellationToken cancellationToken) =>
        ReadAsync(source, SyncProgress.None, cancellationToken);

    public async IAsyncEnumerable<SourceRecord> ReadAsync(ListingSource source, SyncProgress progress, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var config = WebsiteSourceConfig.From(source.Config);
        var baseUrl = new Uri(config.BaseUrl);
        var pattern = new Regex(config.ListingUrlPattern, RegexOptions.None, TimeSpan.FromSeconds(1));
        var robots = await LoadRobotsAsync(baseUrl, config, cancellationToken);
        // A test limit also stops discovery early: a big site has hundreds of index pages to walk first.
        var cap = Math.Min(config.MaxListings, source.TestLimit ?? int.MaxValue);
        // An earlier attempt of this run (cut off by a restart) may have found the pages already, or part of them.
        var checkpoint = progress.Discovery is { } saved && saved.Cap == cap ? saved : null;

        List<DiscoveredLink> links;
        if (checkpoint is { Complete: true })
        {
            links = checkpoint.Links;
        }
        else
        {
            links = config.SitemapUrl is not null
                ? await FromSitemapAsync(new Uri(baseUrl, config.SitemapUrl), config, robots, pattern, cap, cancellationToken)
                : await FromIndexAsync(baseUrl, config, robots, pattern, cap, checkpoint, progress, cancellationToken);
            await progress.SaveDiscoveryAsync(new DiscoveryCheckpoint(links, cap, Complete: true), cancellationToken);
        }

        foreach (var link in links.Take(cap))
        {
            if (progress.AlreadyRead.Contains(link.Id))
            {
                continue;
            }

            var (externalId, url) = (link.Id, new Uri(link.Url));
            if (!robots.Allows(url.PathAndQuery))
            {
                yield return new SourceFailure(url.AbsoluteUri, "robots_disallowed");
                continue;
            }

            await PauseAsync(config, cancellationToken);
            FetchResult page;
            SourceRecord record;
            try
            {
                page = await GetPageAsync(url, config, cancellationToken);
                record = page.IsSuccess
                    ? new SourceItemRecord(new SourceItem(externalId, url.AbsoluteUri, Hash(page.Body), Map(page.Text, url, config, link.Card)), page.Body)
                    : new SourceFailure(url.AbsoluteUri, $"http_{(int)page.Status}");
            }
            catch (FetchException ex) when (ex.Code == "render_unavailable")
            {
                // No browser on this worker: every page would fail the same way, so stop with the reason.
                throw new SourceFatalException("render_unavailable", "The headless browser couldn't be started.", ex);
            }
            catch (FetchException ex)
            {
                record = new SourceFailure(url.AbsoluteUri, ex.Code);
            }

            yield return record;
        }
    }

    private async Task<RobotsRules> LoadRobotsAsync(Uri baseUrl, WebsiteSourceConfig config, CancellationToken cancellationToken)
    {
        try
        {
            var result = await fetcher.GetAsync(new Uri(baseUrl, "/robots.txt"), config.AllowedHosts, cancellationToken);
            if ((int)result.Status is 404 or 410)
            {
                return RobotsRules.AllowAll;
            }

            if (!result.IsSuccess)
            {
                throw new SourceFatalException("robots_unavailable", $"robots.txt answered {(int)result.Status}.");
            }

            var token = fetcherOptions.Value.UserAgent.Split('/')[0];
            return RobotsRules.Parse(result.Text, token);
        }
        catch (FetchException ex)
        {
            throw new SourceFatalException("robots_unavailable", "robots.txt couldn't be read.", ex);
        }
    }

    private async Task<List<DiscoveredLink>> FromSitemapAsync(Uri sitemap, WebsiteSourceConfig config, RobotsRules robots, Regex pattern, int cap, CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, Uri>();
        // Each entry says whether it was only guessed to be a sitemap (a "sitemap" link inside a plain sitemap):
        // such a one that turns out not to be XML is skipped rather than failing the sync.
        var queue = new Queue<(Uri Url, bool Guessed)>([(sitemap, false)]);
        var seen = new HashSet<string>(StringComparer.Ordinal) { sitemap.AbsoluteUri };
        var read = 0;
        while (found.Count < cap && queue.TryDequeue(out var next) && read++ < MaxSitemapReads)
        {
            await PauseAsync(config, cancellationToken);
            XDocument xml;
            try
            {
                var result = await FetchOrFatalAsync(next.Url, config, cancellationToken);
                xml = XDocument.Parse(result.Text);
            }
            catch (System.Xml.XmlException) when (next.Guessed)
            {
                continue;
            }
            catch (SourceFatalException) when (next.Guessed)
            {
                continue;
            }
            catch (System.Xml.XmlException ex)
            {
                throw new SourceFatalException("sitemap_invalid", "The sitemap isn't valid XML.", ex);
            }

            var index = xml.Root?.Name.LocalName == "sitemapindex";
            foreach (var loc in xml.Descendants().Where(e => e.Name.LocalName == "loc").Select(e => e.Value.Trim()))
            {
                if (!Uri.TryCreate(loc, UriKind.Absolute, out var url))
                {
                    continue;
                }

                if (index || (Sitemaps.IsNestedSitemap(url) && ExternalId(pattern, url) is null))
                {
                    if (seen.Add(url.AbsoluteUri) && config.AllowedHosts.Contains(url.IdnHost, StringComparer.OrdinalIgnoreCase)
                        && robots.Allows(url.PathAndQuery))
                    {
                        queue.Enqueue((url, !index));
                    }
                }
                else if (ExternalId(pattern, url) is { } id)
                {
                    found.TryAdd(id, url);
                }
            }
        }

        return found.Select(kv => new DiscoveredLink(kv.Key, kv.Value.AbsoluteUri)).ToList();
    }

    private async Task<List<DiscoveredLink>> FromIndexAsync(
        Uri baseUrl, WebsiteSourceConfig config, RobotsRules robots, Regex pattern, int cap, DiscoveryCheckpoint? checkpoint, SyncProgress progress,
        CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, DiscoveredLink>();
        foreach (var link in checkpoint?.Links ?? [])
        {
            found.TryAdd(link.Id, link);
        }

        for (var position = checkpoint?.IndexPosition ?? 0; position < config.IndexUrls.Count; position++)
        {
            var resuming = checkpoint is not null && position == checkpoint.IndexPosition && checkpoint.Template is not null;
            var template = resuming ? checkpoint!.Template! : config.IndexUrls[position];
            var paged = template.Contains("{page}", StringComparison.Ordinal);
            var read = 0;
            for (var page = resuming ? checkpoint!.NextPage : 1; page <= (paged ? config.MaxIndexPages : 1) && found.Count < cap; page++)
            {
                var url = PageUrl(baseUrl, template, page);
                if (!robots.Allows(url.PathAndQuery))
                {
                    throw new SourceFatalException("robots_disallowed", "robots.txt disallows the listing index.");
                }

                if (await ReadIndexPageAsync(url, config, pattern, found, cancellationToken) == 0)
                {
                    break;
                }

                if (!paged && found.Count < cap && await FindPagingAsync(baseUrl, template, config, robots, pattern, found, cancellationToken) is { } pagedTemplate)
                {
                    // The index has more pages than the map said (page 2 is read already): go on from page 3.
                    (template, paged) = (pagedTemplate, true);
                    page = 2;
                }

                if (++read % CheckpointEvery == 0)
                {
                    await progress.SaveDiscoveryAsync(
                        new DiscoveryCheckpoint([.. found.Values], cap, Complete: false, position, template, page + 1), cancellationToken);
                }
            }
        }

        return [.. found.Values];
    }

    /// <summary>
    /// An index without "{page}" in its address may still have numbered pages that the site moves
    /// through with buttons (no links to follow). The usual address forms are tried for page 2, and
    /// the first that shows listings not seen on page 1 is used for the rest.
    /// </summary>
    private async Task<string?> FindPagingAsync(
        Uri baseUrl, string template, WebsiteSourceConfig config, RobotsRules robots, Regex pattern, Dictionary<string, DiscoveredLink> found, CancellationToken cancellationToken)
    {
        foreach (var candidate in PagedTemplates(template))
        {
            var url = PageUrl(baseUrl, candidate, 2);
            if (!config.AllowedHosts.Contains(url.IdnHost, StringComparer.OrdinalIgnoreCase) || !robots.Allows(url.PathAndQuery))
            {
                continue;
            }

            try
            {
                if (await ReadIndexPageAsync(url, config, pattern, found, cancellationToken) > 0)
                {
                    return candidate;
                }
            }
            catch (SourceFatalException ex) when (ex.Code == "index_unavailable")
            {
                // That form isn't how this site pages; try the next.
            }
        }

        return null;
    }

    /// <summary>"/properties" → "/properties?page={page}", "/properties/page/{page}"; a query gets "&amp;page={page}".</summary>
    internal static IEnumerable<string> PagedTemplates(string template)
    {
        var (path, query) = template.IndexOf('?', StringComparison.Ordinal) is var q and >= 0 ? (template[..q], template[q..]) : (template, "");
        yield return query.Length > 0 ? $"{template}&page={{page}}" : $"{template}?page={{page}}";
        if (path.Length > 1)
        {
            yield return $"{path.TrimEnd('/')}/page/{{page}}{query}";
        }
    }

    private static Uri PageUrl(Uri baseUrl, string template, int page) =>
        new(baseUrl, template.Replace("{page}", page.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));

    /// <returns>How many listings the page added that weren't found before.</returns>
    private async Task<int> ReadIndexPageAsync(Uri url, WebsiteSourceConfig config, Regex pattern, Dictionary<string, DiscoveredLink> found, CancellationToken cancellationToken)
    {
        await PauseAsync(config, cancellationToken);
        var result = await FetchOrFatalAsync(url, config, cancellationToken, page: true);
        var before = found.Count;
        using var document = Parser.ParseDocument(result.Text);
        foreach (var (id, link, card) in ListingCards(document, url, pattern))
        {
            Dictionary<string, string>? values = null;
            foreach (var (name, selector) in config.CardFields)
            {
                if (Read(card, selector).FirstOrDefault() is { } value)
                {
                    (values ??= [])[name] = value;
                }
            }

            found.TryAdd(id, new DiscoveredLink(id, link.AbsoluteUri, values));
        }

        return found.Count - before;
    }

    /// <summary>
    /// The listing links on a list page, each with its card: the largest element around the link that holds no
    /// other listing's link (the tile with its photo, price, Sale or Rent...).
    /// </summary>
    internal static List<(string Id, Uri Url, IElement Card)> ListingCards(IDocument document, Uri pageUrl, Regex pattern)
    {
        var links = new List<(string Id, Uri Url, IElement Anchor)>();
        foreach (var anchor in document.QuerySelectorAll("a[href]"))
        {
            if (Uri.TryCreate(pageUrl, anchor.GetAttribute("href"), out var link) && ExternalId(pattern, link) is { } id)
            {
                links.Add((id, link, anchor));
            }
        }

        var ids = links.ToDictionary(l => l.Anchor, l => l.Id);
        var cards = new List<(string, Uri, IElement)>();
        foreach (var (id, url, anchor) in links.DistinctBy(l => l.Id))
        {
            var card = anchor;
            while (card.ParentElement is { } parent && parent.LocalName is not ("body" or "html")
                   && parent.QuerySelectorAll("a[href]").All(a => !ids.TryGetValue(a, out var other) || other == id))
            {
                card = parent;
            }

            cards.Add((id, url, card));
        }

        return cards;
    }

    /// <summary>An HTML page of the site: rendered in a browser when the site needs JavaScript.</summary>
    private Task<FetchResult> GetPageAsync(Uri url, WebsiteSourceConfig config, CancellationToken cancellationToken) =>
        config.Render
            ? renderer.RenderAsync(url, config.AllowedHosts, cancellationToken)
            : fetcher.GetAsync(url, config.AllowedHosts, cancellationToken);

    private async Task<FetchResult> FetchOrFatalAsync(Uri url, WebsiteSourceConfig config, CancellationToken cancellationToken, bool page = false)
    {
        try
        {
            var result = page
                ? await GetPageAsync(url, config, cancellationToken)
                : await fetcher.GetAsync(url, config.AllowedHosts, cancellationToken);
            return result.IsSuccess
                ? result
                : throw new SourceFatalException("index_unavailable", $"{url.PathAndQuery} answered {(int)result.Status}.");
        }
        catch (FetchException ex) when (ex.Code == "render_unavailable")
        {
            // Not the site's fault: keep the reader map, report the missing browser.
            throw new SourceFatalException("render_unavailable", "The headless browser couldn't be started.", ex);
        }
        catch (FetchException ex)
        {
            throw new SourceFatalException("index_unavailable", $"{url.PathAndQuery} couldn't be read ({ex.Code}).", ex);
        }
    }

    private static string? ExternalId(Regex pattern, Uri url)
    {
        var match = pattern.Match(url.AbsoluteUri);
        if (!match.Success)
        {
            return null;
        }

        var group = match.Groups["id"].Success ? match.Groups["id"] : match.Groups.Count > 1 ? match.Groups[1] : match.Groups[0];
        return group.Value;
    }

    private Task PauseAsync(WebsiteSourceConfig config, CancellationToken cancellationToken) =>
        config.DelayMs > 0 ? Task.Delay(TimeSpan.FromMilliseconds(config.DelayMs), time, cancellationToken) : Task.CompletedTask;

    private static string Hash(byte[] body) => Convert.ToHexStringLower(SHA256.HashData(body));

    /// <summary>Reads the configured fields. Contact details are never configured or stored.</summary>
    internal static ListingContent Map(string html, Uri pageUrl, WebsiteSourceConfig config, IReadOnlyDictionary<string, string>? card = null)
    {
        using var document = Parser.ParseDocument(html);
        // The page's own value first; what its card on the list page showed fills what the page leaves out.
        string? One(string field) =>
            (config.Fields.TryGetValue(field, out var selector) ? Read(document, selector).FirstOrDefault() : null)
            ?? card?.GetValueOrDefault(field);

        var priceText = One("price");
        var (amount, currency) = ParsePrice(priceText, config.DefaultCurrency);
        var title = One("title");
        var description = One("description");
        // The listing's own words win over the site's tag, which can be wrong; with no evidence the deal type stays unknown.
        var tag = MapDealType(One("dealType"), config.DealTypeMap);
        var dealType = RealEstateDealType.Resolve(tag, title, description, priceText, pageUrl) ?? tag;

        var attributes = new Dictionary<string, JsonElement>();
        foreach (var (name, selector) in config.Attributes)
        {
            if (Read(document, selector).FirstOrDefault() is { } value)
            {
                attributes[name] = JsonSerializer.SerializeToElement(value);
            }
        }

        var photos = config.Fields.TryGetValue("photos", out var photoSelector)
            ? ReadPhotos(document, photoSelector)
                .Select(p => (Url: Uri.TryCreate(pageUrl, p.Src, out var u) ? u.AbsoluteUri : null, p.Alt))
                .Where(p => p.Url is not null)
                .ToList()
            : [];

        return new ListingContent
        {
            Ref = One("ref"),
            DealType = dealType,
            Category = One("category"),
            Title = title,
            Description = description,
            PriceAmount = amount,
            PriceCurrency = amount is null ? null : currency,
            PricePeriod = PeriodFor(amount, dealType),
            Location = One("location"),
            Attributes = attributes,
            PhotoUrls = photos.Select(p => p.Url!).ToList(),
            PhotoCaptions = photos.Any(p => p.Alt is not null) ? photos.Select(p => p.Alt).ToList() : null,
        };
    }

    /// <summary>A rent is monthly, a sale is a total; with the deal type unknown the period is too (never assumed).</summary>
    internal static PricePeriod? PeriodFor(long? amount, string? dealType) =>
        amount is null ? null : dealType switch { "rent" => PricePeriod.Monthly, "sale" => PricePeriod.Total, _ => null };

    /// <summary>
    /// The site's wording to the vertical's deal type: an exact match first ("Rental"), then a site word inside the
    /// text ("For Rent", "Property for Sale"). Unknown wording is kept as it is, and the vertical rejects it.
    /// </summary>
    internal static string? MapDealType(string? text, IReadOnlyDictionary<string, string> map)
    {
        if (text is null)
        {
            return null;
        }

        if (map.FirstOrDefault(kv => kv.Key.Equals(text, StringComparison.OrdinalIgnoreCase)).Value is { } exact)
        {
            return exact;
        }

        var words = map
            .Where(kv => Regex.IsMatch(text, $@"(?<!\p{{L}}){Regex.Escape(kv.Key)}(?!\p{{L}})", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)))
            .Select(kv => kv.Value)
            .Distinct()
            .ToList();
        return words.Count == 1 ? words[0] : text;
    }

    /// <summary>The values one selector reads on a page (used to check a proposed reader map).</summary>
    public static List<string> ReadValues(string html, FieldSelector selector)
    {
        using var document = Parser.ParseDocument(html);
        return Read(document, selector);
    }

    /// <summary>
    /// The gallery's photos: each element's value as <see cref="Read"/> takes it, with the image's alt text (the element's
    /// own, or that of the image inside a gallery link), which photo-label checks read.
    /// </summary>
    private static List<(string Src, string? Alt)> ReadPhotos(IParentNode document, FieldSelector selector)
    {
        IEnumerable<IElement> elements;
        try
        {
            elements = document.QuerySelectorAll(selector.Selector);
        }
        catch (DomException)
        {
            return [];
        }

        var photos = new List<(string, string?)>();
        foreach (var element in elements)
        {
            var value = selector.Attribute is not null ? element.GetAttribute(selector.Attribute) : element.TextContent;
            value = value is null ? null : Whitespace().Replace(value, " ").Trim();
            if (value is { Length: > 0 } && selector.Pattern is not null)
            {
                var match = Regex.Match(value, selector.Pattern, RegexOptions.None, TimeSpan.FromSeconds(1));
                value = match.Success ? (match.Groups.Count > 1 ? match.Groups[1].Value : match.Value).Trim() : null;
            }

            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            var image = element.LocalName == "img" ? element : element.QuerySelector("img");
            var alt = image?.GetAttribute("alt") is { } a ? Whitespace().Replace(a, " ").Trim() : null;
            photos.Add((value, string.IsNullOrEmpty(alt) ? null : alt));
        }

        return photos;
    }

    private static List<string> Read(IParentNode document, FieldSelector selector)
    {
        IEnumerable<IElement> elements;
        try
        {
            elements = selector.All || selector.Label is not null
                ? document.QuerySelectorAll(selector.Selector)
                : document.QuerySelector(selector.Selector) is { } one ? [one] : [];
        }
        catch (DomException)
        {
            return [];
        }

        var values = new List<string>();
        foreach (var element in elements)
        {
            var value = selector.Attribute is not null ? element.GetAttribute(selector.Attribute)
                : selector.Label is not null ? RowText(element)
                : element.TextContent;
            value = value is null ? null : Whitespace().Replace(value, " ").Trim();
            if (selector.Label is { } label)
            {
                value = AfterLabel(value, label);
                if (value is null)
                {
                    continue;
                }
            }
            if (value is { Length: > 0 } && selector.Pattern is not null)
            {
                var match = Regex.Match(value, selector.Pattern, RegexOptions.None, TimeSpan.FromSeconds(1));
                value = match.Success ? (match.Groups.Count > 1 ? match.Groups[1].Value : match.Value).Trim() : null;
            }

            if (!string.IsNullOrEmpty(value))
            {
                values.Add(value);
                if (selector.Label is not null && !selector.All)
                {
                    break;
                }
            }
        }

        return values;
    }

    /// <summary>
    /// A label row's words with its parts kept apart ("<span>Floor</span><span>1</span>" → "Floor 1"), an icon's
    /// alt text counting as words ("<img alt="bathroom icon"><span>2</span>" → "bathroom icon 2").
    /// </summary>
    private static string RowText(IElement row) => string.Join(' ', row.Descendants().Select(node => node switch
    {
        IText text => text.Data,
        IElement { LocalName: "img" } image => image.GetAttribute("alt"),
        _ => null,
    }).OfType<string>());

    /// <summary>"Floor: 1" after the label "Floor" → "1"; null when the text doesn't start with the label as a whole word.</summary>
    internal static string? AfterLabel(string? text, string label)
    {
        label = Whitespace().Replace(label, " ").Trim().TrimEnd(':').Trim();
        if (text is null || label.Length == 0 || !text.StartsWith(label, StringComparison.OrdinalIgnoreCase)
            || (text.Length > label.Length && char.IsLetterOrDigit(text[label.Length]) && char.IsLetterOrDigit(label[^1])))
        {
            return null;
        }

        var rest = text[label.Length..].TrimStart(' ', ':', '-', '\u2013', '\u00a0').Trim();
        return rest.Length > 0 ? rest : null;
    }

    /// <summary>"USD 250,000", "$1,200", "250000" → amount and currency; "On request" → none.</summary>
    internal static (long? Amount, string? Currency) ParsePrice(string? text, string defaultCurrency)
    {
        if (text is null)
        {
            return (null, null);
        }

        var match = PricePattern().Match(text);
        if (!match.Success || !long.TryParse(match.Groups["amount"].Value.Replace(",", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal), out var amount))
        {
            return (null, null);
        }

        var symbol = (match.Groups["pre"].Success ? match.Groups["pre"].Value : match.Groups["post"].Value).ToUpperInvariant();
        var currency = symbol switch
        {
            "" => defaultCurrency,
            "$" => "USD",
            "€" => "EUR",
            "L.L." or "LL" => "LBP",
            _ => symbol,
        };
        return (amount, currency);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"(?<pre>[A-Za-z]{3}|\$|€)?\s*(?<amount>\d{1,3}(?:[, ]\d{3})+|\d+)(?:\.\d+)?\s*(?<post>[A-Za-z]{3}|L\.L\.|\$)?", RegexOptions.None, 1000)]
    private static partial Regex PricePattern();
}
