using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using BaytReel.Core.Ai;
using BaytReel.Core.Listings;
using BaytReel.Core.Verticals;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Sources;

/// <summary>The site couldn't be mapped; <see cref="Code"/> goes on the sync run as "fatal:reader_{code}".</summary>
public sealed class ReaderDetectionException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Why a page the detector asked for gave nothing: a fetch code ("timeout", "render_failed") or an HTTP status.</summary>
internal sealed class FetchFailures
{
    public string? Home { get; set; }
}

/// <summary>
/// Works out a website's reader map (architecture §4.5) when a source was added with its address only:
/// finds the listing pages from the sitemap or the home page, then asks the AI where each field sits
/// on two sample listings. The AI only proposes; every pattern and selector is checked against the
/// pages by code, and what reads nothing is dropped. Pages go to the AI as untrusted data, with phone
/// numbers, emails and contact links removed first.
/// </summary>
public sealed partial class ReaderMapDetector(
    ISafeFetcher fetcher,
    IPageRenderer renderer,
    IAiService ai,
    VerticalRegistry verticals,
    IOptions<FetcherOptions> fetcherOptions,
    ILogger<ReaderMapDetector> logger)
{
    /// <summary>Marks a map the AI worked out, so a later sync that reads nothing can work it out again.</summary>
    public const string DetectedMarker = "readerDetectedBy";

    /// <summary>
    /// What the detector knows how to find. Bump it when detection learns something new (v2: fields from listing
    /// cards, such as a deal type shown only on list pages); a map the AI made with an older version is worked out
    /// again on the next sync, so existing sources get the improvement. Hand-made maps are never touched.
    /// </summary>
    public const int MapVersion = 3;

    public const string MapVersionKey = "readerMapVersion";

    /// <summary>Attributes the site's search filters cover (written when the list page has a search form).</summary>
    public const string SearchFieldsKey = "searchFields";

    private const int MaxCandidates = 300;
    private const int MaxSitemapReads = 10;
    private const int MaxSitemapChildren = 5;
    private const int MaxPageChars = 40_000;
    private static readonly HtmlParser Parser = new();

    private static readonly string[] CoreFields = ["ref", "title", "dealType", "category", "price", "location", "description", "photos"];

    /// <summary>What a list card may fill in for its listing page; a card's text is too short for the rest.</summary>
    private static readonly string[] CardFieldNames = ["ref", "title", "dealType", "category", "price", "location"];

    internal static readonly AiTask<PagesAnswer> PagesTask = new()
    {
        Name = "core.detect_listing_pages",
        PromptVersion = "v2",
        Urgency = AiUrgency.Bulk,
        MaxTokens = 1000,
        Effort = AiEffort.Low,
        Instructions = """
            You look at links found on a real-estate agency's website and say which of them are pages of single
            listings (one property each). Answer with a regular expression (.NET syntax) that matches the full URL of
            every single-listing page and nothing else, with a named group "id" capturing the part that identifies the
            listing. If the links came from a sitemap and it lists the listing pages, set useSitemap to true. Also give
            indexUrl: the path of a page that lists many listings (the one where visitors search and filter, if there
            is one), with "{page}" where the page number goes when the list has numbered pages (for example
            "/properties?page={page}"); null if you can't tell.
            """,
        OutputSchema = Schema("""
            {"type":"object","properties":{
              "listingUrlPattern":{"type":"string"},
              "useSitemap":{"type":"boolean"},
              "indexUrl":{"type":["string","null"]}
            },"required":["listingUrlPattern","useSitemap","indexUrl"],"additionalProperties":false}
            """),
    };

    internal static readonly AiTask<FieldsAnswer> FieldsTask = new()
    {
        Name = "core.detect_listing_fields",
        PromptVersion = "v3",
        Urgency = AiUrgency.Bulk,
        MaxTokens = 3000,
        Effort = AiEffort.Medium,
        Instructions = """
            You get the HTML of two listing pages from the same real-estate website. For each field you can find, give
            a CSS selector that finds it on both pages. Use stable selectors (classes, ids, itemprop, structure), not
            text that changes between listings. Give "attribute" when the value is in an attribute (for example "src"
            of an image or "content" of a meta tag), and "pattern" (a .NET regular expression whose group 1 is the
            value) when the element holds more than the value, for example "(\d+)" for "3 Bedrooms".
            When details are shown as label/value rows that appear only when filled (so a row's position changes
            between listings), never select a row by its position: give a selector that matches every such row and
            "label": the label text as the page shows it (for example "Floor"), or the alt text of the row's icon
            when an icon stands for the label (for example "bathroom icon"); the value is then the row's text after the
            label. Icons that come and go (a shop shows no bedrooms icon) are such rows too.
            Fields: ref (the listing's reference code), title, dealType (sale or rent wording), category (apartment,
            villa, land...), price, location (area name), description, photos (the gallery images; use the attribute
            holding the image URL). Attributes: the vertical attribute names listed in the "attributes" data block.
            Map attributes only from separately presented structured details (including labeled rows and icons).
            Never infer an attribute from free-form title or description text or create a field the site does not have.
            For dealTypeMap, give the site's wording for sale and for rent if you see it (on the pages or the cards).
            You may also get listing cards: the tiles a list page shows for listings ("listing_card_N" blocks). For
            fields the listing pages don't show but the cards do (often dealType), give cardFields: selectors that
            find the value inside a card, relative to the card. Leave cardFields empty when the pages show everything.
            You may also get "search_form": the search filters the site's list page offers visitors. Give
            searchAttributes: the names from the "attributes" block that those filters let visitors search by (for
            example "Floor" gives floor, "Area (m²)" gives size_sqm, "Furnished" gives furnished); leave out filters
            that are only tick boxes for amenities. For a searchAttribute the sample pages don't show, when the pages
            show other details as label rows, still give its row selector with the label the pages would most likely
            use (usually the filter's wording).
            Never give selectors for agent, owner or contact details (names, phone numbers, emails). Leave out any field
            you can't find; don't guess.
            """,
        OutputSchema = Schema("""
            {"type":"object","properties":{
              "fields":{"type":"array","items":{"$ref":"#/$defs/selector"}},
              "attributes":{"type":"array","items":{"$ref":"#/$defs/selector"}},
              "cardFields":{"type":"array","items":{"$ref":"#/$defs/selector"}},
              "searchAttributes":{"type":"array","items":{"type":"string"}},
              "dealTypeMap":{"type":"array","items":{"type":"object","properties":{
                "siteWord":{"type":"string"},"dealType":{"type":"string","enum":["sale","rent"]}},
                "required":["siteWord","dealType"],"additionalProperties":false}}
            },"required":["fields","attributes","cardFields","searchAttributes","dealTypeMap"],"additionalProperties":false,
            "$defs":{"selector":{"type":"object","properties":{
              "name":{"type":"string"},"selector":{"type":"string"},
              "attribute":{"type":["string","null"]},"pattern":{"type":["string","null"]},"label":{"type":["string","null"]}},
              "required":["name","selector","attribute","pattern","label"],"additionalProperties":false}}}
            """),
    };

    internal sealed record PagesAnswer(string ListingUrlPattern, bool UseSitemap, string? IndexUrl);

    internal sealed record SelectorAnswer(string Name, string Selector, string? Attribute, string? Pattern, string? Label = null);

    internal sealed record DealWord(string SiteWord, string DealType);

    internal sealed record FieldsAnswer(List<SelectorAnswer> Fields, List<SelectorAnswer> Attributes, List<DealWord> DealTypeMap, List<SelectorAnswer>? CardFields = null, List<string>? SearchAttributes = null);

    /// <summary>Failures that a site showing its listings only through JavaScript gives when read plainly.</summary>
    private static readonly string[] RenderMayHelp = ["no_links", "home_unreadable", "no_listing_pages", "no_sample_pages", "fields_not_found"];

    /// <returns>The source's settings with a working reader map added.</returns>
    /// <remarks>
    /// The site is read plainly first. If that finds no listings and a browser is available, it is read
    /// again with its pages rendered, and the map says so (<c>render: true</c>).
    /// </remarks>
    public async Task<Dictionary<string, JsonElement>> DetectAsync(ListingSource source, CancellationToken cancellationToken)
    {
        try
        {
            return await DetectAsync(source, render: false, cancellationToken);
        }
        catch (ReaderDetectionException ex) when (renderer.IsAvailable && RenderMayHelp.Contains(ex.Code))
        {
            logger.LogInformation("Source {SourceId} read plainly gave {Code}; reading it again in a browser", source.Id, ex.Code);
            return await DetectAsync(source, render: true, cancellationToken);
        }
    }

    private async Task<Dictionary<string, JsonElement>> DetectAsync(ListingSource source, bool render, CancellationToken cancellationToken)
    {
        var baseUrl = new Uri(source.Config["baseUrl"].GetString()!);
        var hosts = source.Config["allowedHosts"].EnumerateArray().Select(h => h.GetString()!).ToList();
        var related = new AiRelated("listing_source", source.Id.ToString());
        var (robots, sitemapHints) = await LoadRobotsAsync(baseUrl, hosts, cancellationToken);

        // 1. Candidate links: the sitemap first, then the home page.
        var (sitemapUrl, sitemapLinks) = await ReadSitemapAsync(baseUrl, hosts, robots, sitemapHints, cancellationToken);
        var failures = new FetchFailures();
        string? homeHtml = null;
        var homeLinks = await LinksAsync(baseUrl, hosts, robots, render, cancellationToken, failures, h => homeHtml = h);
        var candidates = sitemapLinks.Concat(homeLinks).Distinct().Take(MaxCandidates).ToList();
        if (candidates.Count == 0)
        {
            // Say which: a home page that couldn't be read (or rendered) is a different problem from one without links.
            if (failures.Home is { } why)
            {
                logger.LogWarning("Source {SourceId}: the home page couldn't be read (rendered: {Render}): {Why}", source.Id, render, why);
                throw new ReaderDetectionException(render ? "render_" + why.Replace("render_", "", StringComparison.Ordinal) : "home_unreadable",
                    $"The home page couldn't be {(render ? "rendered" : "read")}: {why}.");
            }

            logger.LogWarning("Source {SourceId}: no sitemap and no links on the home page (rendered: {Render})", source.Id, render);
            throw new ReaderDetectionException("no_links", "Neither a sitemap nor the home page gave any links.");
        }

        // 2. Which links are listings, and how to find them all.
        var pages = (await ai.RunAsync(PagesTask, new AiRequest
        {
            Task = PagesTask.Name,
            Related = related,
            Data =
            [
                new AiData("sitemap_links", string.Join('\n', sitemapLinks.Take(MaxCandidates))),
                new AiData("home_page_links", string.Join('\n', homeLinks.Take(MaxCandidates))),
            ],
        }, cancellationToken)).Output;

        Regex pattern;
        try
        {
            pattern = new Regex(pages.ListingUrlPattern, RegexOptions.None, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException)
        {
            throw new ReaderDetectionException("bad_pattern", "The proposed listing URL pattern isn't a valid expression.");
        }

        string? indexUrl = null;
        string? indexHtml = null;
        string? formHtml = null;
        Uri? indexPage = null;
        List<Uri> listings;
        if (pages.UseSitemap && sitemapUrl is not null && Matching(pattern, sitemapLinks).Count >= 3)
        {
            listings = Matching(pattern, sitemapLinks);
            // The list page still holds the site's search filters.
            if (pages.IndexUrl?.Trim() is { Length: > 0 } listPath
                && Uri.TryCreate(baseUrl, listPath.Replace("{page}", "1", StringComparison.Ordinal), out var listPage)
                && hosts.Contains(listPage.IdnHost, StringComparer.OrdinalIgnoreCase) && robots.Allows(listPage.PathAndQuery))
            {
                formHtml = await TryFetchAsync(listPage, hosts, render, cancellationToken);
            }
        }
        else
        {
            indexUrl = pages.IndexUrl?.Trim();
            if (string.IsNullOrEmpty(indexUrl) || !Uri.TryCreate(baseUrl, indexUrl.Replace("{page}", "1", StringComparison.Ordinal), out var firstIndex)
                || !hosts.Contains(firstIndex.IdnHost, StringComparer.OrdinalIgnoreCase))
            {
                listings = Matching(pattern, homeLinks);
                indexUrl = listings.Count >= 3 ? "/" : null;
                (indexHtml, indexPage) = (homeHtml, baseUrl);
            }
            else
            {
                listings = Matching(pattern, await LinksAsync(firstIndex, hosts, robots, render, cancellationToken, html: h => indexHtml = h));
                indexPage = firstIndex;
            }

            if (indexUrl is null || listings.Count < 3)
            {
                throw new ReaderDetectionException("no_listing_pages", "Neither the sitemap nor the site's pages link to at least three listings.");
            }
        }

        // 3. Where each field sits, from two sample listings.
        var samples = new List<(Uri Url, string Html)>();
        foreach (var url in listings.Where(u => robots.Allows(u.PathAndQuery)).Take(5))
        {
            if (await TryFetchAsync(url, hosts, render, cancellationToken) is { } html)
            {
                samples.Add((url, html));
            }

            // Three, so that details shown only when filled (a floor, a parking count) are more likely on one of them.
            if (samples.Count == 3)
            {
                break;
            }
        }

        if (samples.Count == 0)
        {
            throw new ReaderDetectionException("no_sample_pages", "No listing page could be read.");
        }

        // The cards of the sample listings on the list page, wrapped as small documents to try selectors on.
        var cards = new List<(Uri Url, string Html)>();
        if (indexHtml is not null && indexPage is not null)
        {
            using var indexDocument = Parser.ParseDocument(indexHtml);
            cards = WebsiteSource.ListingCards(indexDocument, indexPage, pattern)
                .Where(c => c.Card.LocalName != "a" || c.Card.Children.Length > 0)
                .Take(2)
                .Select(c => (c.Url, $"<html><body>{c.Card.OuterHtml}</body></html>"))
                .ToList();
        }

        // The search filters visitors get: what the site really has, so checks ask only for those (see FieldsInUse).
        var searchForm = (formHtml ?? indexHtml) is { } listHtml ? SearchForm.Text(listHtml) : null;
        if (searchForm is null && homeHtml is not null)
        {
            searchForm = SearchForm.Text(homeHtml);
        }

        var vertical = verticals.Get(source.Vertical);
        var attributeNames = vertical.Attributes.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        var fields = (await ai.RunAsync(FieldsTask, new AiRequest
        {
            Task = FieldsTask.Name,
            Related = related,
            Data =
            [
                new AiData("attributes", string.Join(", ", attributeNames)),
                .. samples.Select((s, i) => new AiData($"listing_page_{i + 1}", Reduce(s.Html))),
                .. cards.Select((c, i) => new AiData($"listing_card_{i + 1}", Reduce(c.Html))),
                .. (searchForm is null ? Array.Empty<AiData>() : [new AiData("search_form", searchForm)]),
            ],
        }, cancellationToken)).Output;

        // 4. Keep only what reads a value on the sample pages.
        var keptFields = Keep(fields.Fields.Where(f => CoreFields.Contains(f.Name)), samples, photos: true);
        var keptAttributes = Keep(fields.Attributes.Where(a => attributeNames.Contains(a.Name)), samples, photos: false);
        var searchAttributes = searchForm is null ? [] : (fields.SearchAttributes ?? []).Where(attributeNames.Contains).Distinct().Order(StringComparer.Ordinal).ToList();
        // A searchable detail none of the samples happened to show: kept when it is a label row like others that read.
        foreach (var answer in fields.Attributes.Where(a => searchAttributes.Contains(a.Name) && !keptAttributes.ContainsKey(a.Name)
                     && a.Label is { Length: > 0 and <= 60 } && a.Pattern is null && a.Attribute is null))
        {
            if (keptAttributes.Values.Any(k => k.Label is not null && k.Selector == answer.Selector))
            {
                keptAttributes[answer.Name] = new FieldSelector { Selector = answer.Selector, Label = answer.Label!.Trim() };
            }
        }

        // Card fields only for what the pages don't give, and only when they read something on the sample cards.
        var keptCardFields = Keep((fields.CardFields ?? []).Where(f => CardFieldNames.Contains(f.Name) && !keptFields.ContainsKey(f.Name)), cards, photos: false);
        if (!keptFields.ContainsKey("title") && !keptFields.ContainsKey("ref"))
        {
            throw new ReaderDetectionException("fields_not_found", "Neither the title nor the REF could be read on the sample pages.");
        }

        var dealTypes = vertical.DealTypes.ToHashSet(StringComparer.Ordinal);
        var config = new Dictionary<string, JsonElement>(source.Config)
        {
            ["listingUrlPattern"] = JsonSerializer.SerializeToElement(pages.ListingUrlPattern),
            ["fields"] = JsonSerializer.SerializeToElement(keptFields, Common.JsonDefaults.Options),
            ["attributes"] = JsonSerializer.SerializeToElement(keptAttributes, Common.JsonDefaults.Options),
            ["dealTypeMap"] = JsonSerializer.SerializeToElement(fields.DealTypeMap
                .Where(d => dealTypes.Contains(d.DealType) && d.SiteWord.Trim().Length is > 0 and <= 60)
                .GroupBy(d => d.SiteWord.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DealType)),
            [DetectedMarker] = JsonSerializer.SerializeToElement("ai"),
            [MapVersionKey] = JsonSerializer.SerializeToElement(MapVersion),
        };
        config.Remove("render");
        if (render)
        {
            config["render"] = JsonSerializer.SerializeToElement(true);
        }

        config.Remove(SearchFieldsKey);
        if (searchAttributes.Count > 0)
        {
            config[SearchFieldsKey] = JsonSerializer.SerializeToElement(searchAttributes);
        }

        config.Remove("sitemapUrl");
        config.Remove("indexUrls");
        config.Remove("cardFields");
        if (keptCardFields.Count > 0)
        {
            config["cardFields"] = JsonSerializer.SerializeToElement(keptCardFields, Common.JsonDefaults.Options);
        }

        if (indexUrl is null)
        {
            config["sitemapUrl"] = JsonSerializer.SerializeToElement(sitemapUrl!.AbsoluteUri);
        }
        else
        {
            config["indexUrls"] = JsonSerializer.SerializeToElement(new[] { indexUrl });
        }

        logger.LogInformation("Reader map worked out for source {SourceId}: {Fields} fields, {Attributes} attributes, rendered: {Render}",
            source.Id, keptFields.Count, keptAttributes.Count, render);
        return config;
    }

    /// <summary>Removes an AI-made map (keeping the address), so the next sync works it out again.</summary>
    public static Dictionary<string, JsonElement> ForgetMap(IReadOnlyDictionary<string, JsonElement> config) =>
        config.Where(kv => kv.Key is "baseUrl" or "allowedHosts" or "delayMs").ToDictionary(kv => kv.Key, kv => kv.Value);

    public static bool IsDetected(IReadOnlyDictionary<string, JsonElement> config) => config.ContainsKey(DetectedMarker);

    /// <summary>An AI-made map from an older detector (or before versions were recorded).</summary>
    public static bool IsOutdated(IReadOnlyDictionary<string, JsonElement> config) =>
        IsDetected(config)
        && !(config.TryGetValue(MapVersionKey, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n >= MapVersion);

    private static Dictionary<string, FieldSelector> Keep(IEnumerable<SelectorAnswer> proposed, List<(Uri Url, string Html)> samples, bool photos)
    {
        var kept = new Dictionary<string, FieldSelector>(StringComparer.Ordinal);
        foreach (var answer in proposed)
        {
            if (kept.ContainsKey(answer.Name) || answer.Selector.Length > 300 || answer.Pattern is { Length: > 200 })
            {
                continue;
            }

            if (answer.Pattern is not null)
            {
                try
                {
                    _ = new Regex(answer.Pattern, RegexOptions.None, TimeSpan.FromSeconds(1));
                }
                catch (ArgumentException)
                {
                    continue;
                }
            }

            var selector = new FieldSelector
            {
                Selector = answer.Selector,
                Attribute = string.IsNullOrWhiteSpace(answer.Attribute) ? null : answer.Attribute.Trim(),
                Pattern = answer.Pattern,
                All = photos && answer.Name == "photos",
                Label = answer.Label?.Trim() is { Length: > 0 and <= 60 } label ? label : null,
            };
            if (samples.Any(s => WebsiteSource.ReadValues(s.Html, selector).Count > 0))
            {
                kept[answer.Name] = selector;
            }
        }

        return kept;
    }

    private static List<Uri> Matching(Regex pattern, IEnumerable<Uri> links) =>
        links.Where(u => pattern.IsMatch(u.AbsoluteUri)).DistinctBy(u => u.AbsoluteUri).ToList();

    private async Task<(RobotsRules Rules, List<string> Sitemaps)> LoadRobotsAsync(Uri baseUrl, List<string> hosts, CancellationToken cancellationToken)
    {
        try
        {
            var result = await fetcher.GetAsync(new Uri(baseUrl, "/robots.txt"), hosts, cancellationToken);
            if ((int)result.Status is 404 or 410)
            {
                return (RobotsRules.AllowAll, []);
            }

            if (!result.IsSuccess)
            {
                throw new ReaderDetectionException("robots_unavailable", $"robots.txt answered {(int)result.Status}.");
            }

            var sitemaps = result.Text.Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.StartsWith("sitemap:", StringComparison.OrdinalIgnoreCase))
                .Select(l => l[8..].Trim())
                .ToList();
            return (RobotsRules.Parse(result.Text, fetcherOptions.Value.UserAgent.Split('/')[0]), sitemaps);
        }
        catch (FetchException)
        {
            throw new ReaderDetectionException("robots_unavailable", "robots.txt couldn't be read.");
        }
    }

    private async Task<(Uri? Url, List<Uri> Links)> ReadSitemapAsync(
        Uri baseUrl, List<string> hosts, RobotsRules robots, List<string> hints, CancellationToken cancellationToken)
    {
        foreach (var hint in hints.Append("/sitemap.xml"))
        {
            if (!Uri.TryCreate(baseUrl, hint, out var url) || !hosts.Contains(url.IdnHost, StringComparer.OrdinalIgnoreCase) || !robots.Allows(url.PathAndQuery))
            {
                continue;
            }

            var links = new List<Uri>();
            var queue = new Queue<Uri>([url]);
            var seen = new HashSet<string>(StringComparer.Ordinal) { url.AbsoluteUri };
            var read = 0;
            while (queue.TryDequeue(out var next) && read++ < MaxSitemapReads && links.Count < 2000)
            {
                if (await TryFetchAsync(next, hosts, cancellationToken) is not { } text)
                {
                    continue;
                }

                XDocument xml;
                try
                {
                    xml = XDocument.Parse(text);
                }
                catch (System.Xml.XmlException)
                {
                    continue;
                }

                var index = xml.Root?.Name.LocalName == "sitemapindex";
                var children = new List<Uri>();
                foreach (var loc in xml.Descendants().Where(e => e.Name.LocalName == "loc").Select(e => e.Value.Trim()))
                {
                    if (Uri.TryCreate(loc, UriKind.Absolute, out var found) && hosts.Contains(found.IdnHost, StringComparer.OrdinalIgnoreCase))
                    {
                        // An index lists sitemaps; a plain sitemap can still point at one (a "dynamic-sitemap" entry).
                        if (index || Sitemaps.IsNestedSitemap(found))
                        {
                            children.Add(found);
                        }
                        else
                        {
                            links.Add(found);
                        }
                    }
                }

                // A big index (hundreds of listing sitemaps) is sampled across its sections, not just its first ones.
                foreach (var child in Sitemaps.Spread(children, MaxSitemapChildren))
                {
                    if (seen.Add(child.AbsoluteUri) && robots.Allows(child.PathAndQuery))
                    {
                        queue.Enqueue(child);
                    }
                }
            }

            if (links.Count > 0)
            {
                // Spread the sample over the whole sitemap rather than its first section.
                var step = Math.Max(1, links.Count / MaxCandidates);
                return (url, links.Where((_, i) => i % step == 0).ToList());
            }
        }

        return (null, []);
    }

    private async Task<List<Uri>> LinksAsync(
        Uri page, List<string> hosts, RobotsRules robots, bool render, CancellationToken cancellationToken, FetchFailures? failures = null,
        Action<string>? html = null)
    {
        if (!robots.Allows(page.PathAndQuery))
        {
            return [];
        }

        if (await TryFetchAsync(page, hosts, render, cancellationToken, why => failures?.Home = why) is not { } text)
        {
            return [];
        }

        html?.Invoke(text);
        using var document = Parser.ParseDocument(text);
        return document.QuerySelectorAll("a[href]")
            .Select(a => Uri.TryCreate(page, a.GetAttribute("href"), out var link) ? link : null)
            .OfType<Uri>()
            .Where(u => u.Scheme is "http" or "https" && hosts.Contains(u.IdnHost, StringComparer.OrdinalIgnoreCase))
            .Select(u => new UriBuilder(u) { Fragment = "" }.Uri)
            .DistinctBy(u => u.AbsoluteUri)
            .ToList();
    }

    private async Task<string?> TryFetchAsync(Uri url, List<string> hosts, CancellationToken cancellationToken) =>
        await TryFetchAsync(url, hosts, render: false, cancellationToken);

    /// <summary>A page's HTML, rendered in a browser when <paramref name="render"/>; null when it can't be read.</summary>
    private async Task<string?> TryFetchAsync(Uri url, List<string> hosts, bool render, CancellationToken cancellationToken, Action<string>? failed = null)
    {
        try
        {
            var result = render
                ? await renderer.RenderAsync(url, hosts, cancellationToken)
                : await fetcher.GetAsync(url, hosts, cancellationToken);
            if (!result.IsSuccess)
            {
                failed?.Invoke($"http_{(int)result.Status}");
                return null;
            }

            return result.Text;
        }
        catch (FetchException ex) when (ex.Code == "render_unavailable")
        {
            throw new ReaderDetectionException("render_unavailable", "The site needs a browser, and none could be started.");
        }
        catch (FetchException ex)
        {
            logger.LogInformation("Reading {Host}{Path} (rendered: {Render}) failed: {Code}", url.IdnHost, url.AbsolutePath, render, ex.Code);
            failed?.Invoke(ex.Code);
            return null;
        }
    }

    /// <summary>The page's body without scripts and styling, contact details removed, cut to a size the AI reads well.</summary>
    internal static string Reduce(string html)
    {
        using var document = Parser.ParseDocument(html);
        foreach (var element in document.QuerySelectorAll("script, style, noscript, svg, iframe, link, form, header nav, footer").ToList())
        {
            element.Remove();
        }

        foreach (var element in document.QuerySelectorAll("a[href^='tel:'], a[href^='mailto:'], a[href*='wa.me'], a[href*='whatsapp']").ToList())
        {
            element.Remove();
        }

        foreach (var element in document.All)
        {
            foreach (var attribute in element.Attributes.ToList())
            {
                if (attribute.Name is not ("class" or "id" or "itemprop" or "alt" or "src" or "data-src" or "content" or "property" or "name"))
                {
                    element.RemoveAttribute(attribute.Name);
                }
            }
        }

        var text = document.Body?.InnerHtml ?? "";
        text = Email().Replace(text, "[email]");
        text = Phone().Replace(text, "[phone]");
        text = Whitespace().Replace(text, " ");
        return text.Length > MaxPageChars ? text[..MaxPageChars] : text;
    }

    private static IReadOnlyDictionary<string, JsonElement> Schema(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    /// <summary>Emails and phone numbers in a text, masked.</summary>
    internal static string MaskContacts(string text) => Phone().Replace(Email().Replace(text, "[email]"), "[phone]");

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex Email();

    /// <summary>
    /// Phone-like numbers: starting with +, 00 or 0 and eight or more digits with the usual separators, or
    /// any run of eight or more digits. Prices keep their thousands separators and stay readable.
    /// </summary>
    [GeneratedRegex(@"(?:\+|\b0)\d[\d\s().\-/]{6,}\d|\b\d{8,}\b")]
    private static partial Regex Phone();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
