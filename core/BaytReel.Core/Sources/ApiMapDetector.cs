using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BaytReel.Core.Ai;
using BaytReel.Core.Listings;
using BaytReel.Core.Security;
using BaytReel.Core.Verticals;
using Microsoft.Extensions.Logging;

namespace BaytReel.Core.Sources;

/// <summary>
/// Works out how to read an agency's listings API (architecture §4.5) when it was added with its address
/// and key only: how the key is sent, how pages are asked for, where the items are and which JSON path
/// holds each field, and whether each listing has a fuller record. The AI only proposes; code checks
/// every proposal against real answers and drops what reads nothing. Answers go to the AI as untrusted
/// data with contact details removed (<see cref="ApiRedaction"/>), and the key is never sent to it.
/// </summary>
public sealed class ApiMapDetector(
    ISafeFetcher fetcher,
    SecretProtector protector,
    IAiService ai,
    VerticalRegistry verticals,
    TimeProvider time,
    ILogger<ApiMapDetector> logger)
{
    private const int MaxSampleChars = 30_000;

    private static readonly string[] CoreFields = ["ref", "title", "dealType", "category", "price", "location", "description", "photos", "url"];

    /// <summary>The usual ways APIs take a key, tried in order with the agency's key.</summary>
    private static readonly ApiAuth[] AuthCandidates =
    [
        new() { Header = "apikey" },
        new() { Header = "x-api-key" },
        new() { Bearer = true },
        new() { Header = "api-key" },
        new() { Header = "Ocp-Apim-Subscription-Key" },
        new() { Query = "api_key" },
        new() { Query = "apikey" },
        new() { Query = "key" },
    ];

    private const string PathRules = """
        Paths: property names joined with dots ("content.Data"); "[]" after a name takes every element of an
        array ("MediaFiles[].Url"), "[0]" the first. A path is read from one item (or one record), not from the
        whole answer. Give "pattern" (a .NET regular expression whose group 1 is the value) only when the value
        holds more than the field, for example "(\d+)" for "3 Bedrooms".
        Fields: ref (the listing's reference code), title, dealType (sale or rent wording), category (apartment,
        villa, land...), price (amount, with its currency if it is in the same value), location (area or city
        name), description, photos (image URLs), url (the listing's public web page). Attributes: the vertical
        attribute names listed in the "attributes" data block. Map attributes only from structured properties, not
        inferred from the title or free-form description. For dealTypeMap, give the API's wording for sale
        and for rent if you see it. Never give paths to agent, owner, user or contact details (names, phone
        numbers, emails). Leave out any field you can't find; don't guess.
        """;

    internal static readonly AiTask<ListAnswer> ListTask = new()
    {
        Name = "core.detect_api_map",
        PromptVersion = "v1",
        Urgency = AiUrgency.Bulk,
        MaxTokens = 3000,
        Effort = AiEffort.Medium,
        Instructions = $$"""
            You get the first answer of a real-estate agency's listings API, with the request that produced it. Say
            how to read every listing from it:
            - itemsPath: the path of the array of listings in the answer ("" when the answer itself is the array).
            - idPath: the path, inside one item, of the listing's unique id.
            - paging: how to ask for page N. "in" is "query" (a URL query parameter) or "body" (a property of the JSON
              body, only when the request is a POST), or "none" when the answer holds every listing. "page" is the
              parameter name (for "body", its dot path in the body, for example "Pager.PageNumber"), "size" the
              page-size parameter or null, "pageSize" a large page size the API probably accepts (at most 100) and
              "firstPage" 0 or 1. Use paging information in the answer (current page, page size, total) as a guide.
            - detailUrl: when items lack the description or the photos and the API probably has one listing's full
              record at an address like the list's (for example ".../Properties?Id={id}" next to ".../Properties/All"),
              that address with "{id}" for the id; otherwise null. detailItemPath: where the record would be in that
              answer, by analogy with the list ("content" when the list is in "content.Data"), or null.
            - fields, attributes and dealTypeMap: how to read each field from one item.
            {{PathRules}}
            """,
        OutputSchema = Schema("""
            {"type":"object","properties":{
              "itemsPath":{"type":"string"},
              "idPath":{"type":"string"},
              "paging":{"type":"object","properties":{
                "in":{"type":"string","enum":["query","body","none"]},
                "page":{"type":"string"},"size":{"type":["string","null"]},
                "pageSize":{"type":"integer"},"firstPage":{"type":"integer"}},
                "required":["in","page","size","pageSize","firstPage"],"additionalProperties":false},
              "detailUrl":{"type":["string","null"]},
              "detailItemPath":{"type":["string","null"]},
              "fields":{"type":"array","items":{"$ref":"#/$defs/path"}},
              "attributes":{"type":"array","items":{"$ref":"#/$defs/path"}},
              "dealTypeMap":{"type":"array","items":{"$ref":"#/$defs/deal"}}
            },"required":["itemsPath","idPath","paging","detailUrl","detailItemPath","fields","attributes","dealTypeMap"],
            "additionalProperties":false,
            "$defs":{
              "path":{"type":"object","properties":{"name":{"type":"string"},"path":{"type":"string"},"pattern":{"type":["string","null"]}},
                "required":["name","path","pattern"],"additionalProperties":false},
              "deal":{"type":"object","properties":{"apiWord":{"type":"string"},"dealType":{"type":"string","enum":["sale","rent"]}},
                "required":["apiWord","dealType"],"additionalProperties":false}}}
            """),
    };

    internal static readonly AiTask<DetailAnswer> DetailTask = new()
    {
        Name = "core.detect_api_detail_fields",
        PromptVersion = "v1",
        Urgency = AiUrgency.Bulk,
        MaxTokens = 2000,
        Effort = AiEffort.Medium,
        Instructions = $"""
            You get the full records of two listings from a real-estate agency's API. Say how to read each field from
            one record.
            {PathRules}
            """,
        OutputSchema = Schema("""
            {"type":"object","properties":{
              "fields":{"type":"array","items":{"$ref":"#/$defs/path"}},
              "attributes":{"type":"array","items":{"$ref":"#/$defs/path"}},
              "dealTypeMap":{"type":"array","items":{"$ref":"#/$defs/deal"}}
            },"required":["fields","attributes","dealTypeMap"],"additionalProperties":false,
            "$defs":{
              "path":{"type":"object","properties":{"name":{"type":"string"},"path":{"type":"string"},"pattern":{"type":["string","null"]}},
                "required":["name","path","pattern"],"additionalProperties":false},
              "deal":{"type":"object","properties":{"apiWord":{"type":"string"},"dealType":{"type":"string","enum":["sale","rent"]}},
                "required":["apiWord","dealType"],"additionalProperties":false}}}
            """),
    };

    internal sealed record PathAnswer(string Name, string Path, string? Pattern);

    internal sealed record DealWord(string ApiWord, string DealType);

    internal sealed record PagingAnswer(string In, string Page, string? Size, int PageSize, int FirstPage);

    internal sealed record ListAnswer(
        string ItemsPath, string IdPath, PagingAnswer Paging, string? DetailUrl, string? DetailItemPath,
        List<PathAnswer> Fields, List<PathAnswer> Attributes, List<DealWord> DealTypeMap);

    internal sealed record DetailAnswer(List<PathAnswer> Fields, List<PathAnswer> Attributes, List<DealWord> DealTypeMap);

    /// <returns>The source's settings with a working map added.</returns>
    public async Task<Dictionary<string, JsonElement>> DetectAsync(ListingSource source, CancellationToken cancellationToken)
    {
        var start = ApiSourceConfig.From(source.Config);
        var key = start.ApiKeyProtected is null ? null : protector.Unprotect(start.ApiKeyProtected);
        var related = new AiRelated("listing_source", source.Id.ToString());

        // 1. How the key is sent, and whether the list is a GET or a POST.
        var (auth, method, first) = await ProbeAsync(start, key, cancellationToken);
        using var firstAnswer = first;

        // 2. Where the items are, how pages work, which path holds each field.
        var vertical = verticals.Get(source.Vertical);
        var attributeNames = vertical.Attributes.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        var list = (await ai.RunAsync(ListTask, new AiRequest
        {
            Task = ListTask.Name,
            Related = related,
            Data =
            [
                new AiData("request", $"{method} {WithoutKey(new Uri(start.Url), auth, key)}"),
                new AiData("attributes", string.Join(", ", attributeNames)),
                new AiData("answer", Sample(firstAnswer.RootElement)),
            ],
        }, cancellationToken)).Output;

        var items = JsonPaths.Elements(firstAnswer.RootElement, list.ItemsPath).SelectMany(ApiItems.Of)
            .Where(e => e.ValueKind == JsonValueKind.Object).ToList();
        var idField = new JsonField { Path = list.IdPath };
        if (items.Count == 0 || IsContactPath(list.IdPath) || items.Count(i => JsonPaths.Values(i, idField).Count > 0) < Math.Max(1, items.Count / 2))
        {
            throw new ReaderDetectionException("api_items_not_found", "The listings or their ids couldn't be found in the API's answer.");
        }

        var config = new ApiSourceConfig
        {
            Url = start.Url,
            AllowedHosts = start.AllowedHosts,
            DelayMs = start.DelayMs,
            ApiKeyProtected = start.ApiKeyProtected,
            Auth = auth,
            Method = method.Method,
            Body = method == HttpMethod.Post ? JsonSerializer.SerializeToElement(new { }) : null,
            ItemsPath = list.ItemsPath,
            IdPath = list.IdPath,
        };

        // 3. Paging: page 2 must bring other listings than page 1, or the answer must already hold them all.
        if (list.Paging.In is "query" or "body" && !string.IsNullOrWhiteSpace(list.Paging.Page) && !IsContactPath(list.Paging.Page))
        {
            var paging = new ApiPaging
            {
                In = list.Paging.In == "body" && method == HttpMethod.Post ? "body" : "query",
                Page = list.Paging.Page.Trim(),
                Size = string.IsNullOrWhiteSpace(list.Paging.Size) ? null : list.Paging.Size.Trim(),
                PageSize = Math.Clamp(list.Paging.PageSize, 10, 100),
                FirstPage = list.Paging.FirstPage == 0 ? 0 : 1,
            };
            config = config with { Paging = paging };
            var page1 = await IdsAsync(config, key, paging.FirstPage, cancellationToken);
            var page2 = await IdsAsync(config, key, paging.FirstPage + 1, cancellationToken);
            if (page1.Count == 0 || (page2.Count > 0 && page2.SetEquals(page1)))
            {
                throw new ReaderDetectionException("api_paging_not_found", "Asking for another page brought the same listings.");
            }
        }

        // 4. Fields that read a value on the sample items.
        var samples = items.Take(5).ToList();
        var fields = Keep(list.Fields.Where(f => CoreFields.Contains(f.Name)), samples);
        var attributes = Keep(list.Attributes.Where(a => attributeNames.Contains(a.Name)), samples);
        var dealWords = list.DealTypeMap.ToList();

        // 5. A fuller record per listing, when the list lacks the description or the photos.
        if (list.DetailUrl is { } detailTemplate && (!fields.ContainsKey("description") || !fields.ContainsKey("photos"))
            && await DetailAsync(config, key, detailTemplate, list.DetailItemPath, samples, idField, related, attributeNames, cancellationToken) is { } detail)
        {
            config = config with { DetailUrl = detail.Url, DetailItemPath = detail.ItemPath, DetailFields = detail.Fields };
            foreach (var (name, field) in detail.Attributes)
            {
                attributes.TryAdd(name, field);
            }

            dealWords.AddRange(detail.DealWords);
        }

        if (!fields.ContainsKey("title") && !fields.ContainsKey("ref") && !config.DetailFields.ContainsKey("title") && !config.DetailFields.ContainsKey("ref"))
        {
            throw new ReaderDetectionException("fields_not_found", "Neither the title nor the REF could be read from the API.");
        }

        var dealTypes = vertical.DealTypes.ToHashSet(StringComparer.Ordinal);
        config = config with
        {
            Fields = fields,
            Attributes = attributes,
            DealTypeMap = dealWords
                .Where(d => dealTypes.Contains(d.DealType) && d.ApiWord.Trim().Length is > 0 and <= 60)
                .GroupBy(d => d.ApiWord.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DealType),
        };

        var result = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(config, Common.JsonDefaults.Options), Common.JsonDefaults.Options)!;
        result = result.Where(kv => kv.Value.ValueKind != JsonValueKind.Null).ToDictionary(kv => kv.Key, kv => kv.Value);
        result[ReaderMapDetector.DetectedMarker] = JsonSerializer.SerializeToElement("ai");
        logger.LogInformation("API map worked out for source {SourceId}: {Method}, paged: {Paged}, {Fields} fields, detail: {Detail}",
            source.Id, config.Method, config.Paging is not null, fields.Count + config.DetailFields.Count, config.DetailUrl is not null);
        return result;
    }

    /// <summary>Removes an AI-made map (keeping the address and key), so the next sync works it out again.</summary>
    public static Dictionary<string, JsonElement> ForgetMap(IReadOnlyDictionary<string, JsonElement> config) =>
        config.Where(kv => kv.Key is "url" or "allowedHosts" or "delayMs" or "apiKeyProtected").ToDictionary(kv => kv.Key, kv => kv.Value);

    private async Task<(ApiAuth? Auth, HttpMethod Method, JsonDocument Answer)> ProbeAsync(ApiSourceConfig config, string? key, CancellationToken cancellationToken)
    {
        var url = new Uri(config.Url);
        var auths = key is null ? new ApiAuth?[] { null } : AuthCandidates.Cast<ApiAuth?>().ToArray();
        var refused = false;
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post })
        {
            foreach (var auth in auths)
            {
                await PauseAsync(config, cancellationToken);
                FetchResult result;
                try
                {
                    var target = ApiSource.Authorize(url, auth, key, out var headers);
                    result = await fetcher.SendAsync(method, target, config.AllowedHosts, headers, method == HttpMethod.Post ? "{}"u8.ToArray() : null, cancellationToken);
                }
                catch (FetchException ex)
                {
                    throw new ReaderDetectionException("api_unreachable", $"The API couldn't be reached ({ex.Code}).");
                }

                refused |= (int)result.Status is 401 or 403;
                if (result.IsSuccess && TryParse(result.Body) is { } answer)
                {
                    if (HasObjects(answer.RootElement))
                    {
                        return (auth, method, answer);
                    }

                    answer.Dispose();
                }

                if ((int)result.Status is 404 or 405 or 415)
                {
                    break; // this method isn't the one; other keys won't change that
                }
            }
        }

        throw refused
            ? new ReaderDetectionException("api_key_refused", "The API refused the key in every usual place.")
            : new ReaderDetectionException("api_no_listings", "The API answered without a list of listings.");
    }

    private async Task<HashSet<string>> IdsAsync(ApiSourceConfig config, string? key, int page, CancellationToken cancellationToken)
    {
        await PauseAsync(config, cancellationToken);
        var call = ApiSource.ListRequest(config, key, page);
        try
        {
            var result = await fetcher.SendAsync(call.Method, call.Url, config.AllowedHosts, call.Headers, call.Body, cancellationToken);
            using var answer = result.IsSuccess ? TryParse(result.Body) : null;
            if (answer is null)
            {
                return [];
            }

            var id = new JsonField { Path = config.IdPath };
            return JsonPaths.Elements(answer.RootElement, config.ItemsPath).SelectMany(ApiItems.Of)
                .Select(i => JsonPaths.Values(i, id).FirstOrDefault()).OfType<string>().ToHashSet(StringComparer.Ordinal);
        }
        catch (FetchException)
        {
            return [];
        }
    }

    private sealed record Detail(string Url, string? ItemPath, Dictionary<string, JsonField> Fields, Dictionary<string, JsonField> Attributes, List<DealWord> DealWords);

    private async Task<Detail?> DetailAsync(
        ApiSourceConfig config, string? key, string template, string? itemPath, List<JsonElement> items, JsonField idField,
        AiRelated related, HashSet<string> attributeNames, CancellationToken cancellationToken)
    {
        if (!template.Contains("{id}", StringComparison.Ordinal)
            || !Uri.TryCreate(new Uri(config.Url), template.Replace("{id}", "0", StringComparison.Ordinal), out var probe)
            || !config.AllowedHosts.Contains(probe.IdnHost, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        var absolute = new Uri(new Uri(config.Url), template.Replace("{id}", "__id__", StringComparison.Ordinal)).AbsoluteUri.Replace("__id__", "{id}", StringComparison.Ordinal);
        var records = new List<JsonElement>();
        foreach (var item in items.Take(2))
        {
            if (JsonPaths.Values(item, idField).FirstOrDefault() is not { } id)
            {
                continue;
            }

            await PauseAsync(config, cancellationToken);
            try
            {
                var url = ApiSource.Authorize(new Uri(absolute.Replace("{id}", Uri.EscapeDataString(id), StringComparison.Ordinal)), config, key, out var headers);
                var result = await fetcher.SendAsync(HttpMethod.Get, url, config.AllowedHosts, headers, null, cancellationToken);
                using var answer = result.IsSuccess ? TryParse(result.Body) : null;
                if (answer is not null && JsonPaths.Elements(answer.RootElement, itemPath).FirstOrDefault() is { ValueKind: JsonValueKind.Object } record
                    && JsonPaths.Values(record, idField).FirstOrDefault() == id)
                {
                    records.Add(record.Clone());
                }
            }
            catch (FetchException)
            {
                // No detail record then.
            }
        }

        if (records.Count == 0)
        {
            return null;
        }

        var answerFields = (await ai.RunAsync(DetailTask, new AiRequest
        {
            Task = DetailTask.Name,
            Related = related,
            Data =
            [
                new AiData("attributes", string.Join(", ", attributeNames)),
                .. records.Select((r, i) => new AiData($"record_{i + 1}", Sample(r))),
            ],
        }, cancellationToken)).Output;

        var fields = Keep(answerFields.Fields.Where(f => CoreFields.Contains(f.Name)), records);
        return fields.Count == 0
            ? null
            : new Detail(absolute, itemPath, fields, Keep(answerFields.Attributes.Where(a => attributeNames.Contains(a.Name)), records), answerFields.DealTypeMap);
    }

    private static Dictionary<string, JsonField> Keep(IEnumerable<PathAnswer> proposed, List<JsonElement> samples)
    {
        var kept = new Dictionary<string, JsonField>(StringComparer.Ordinal);
        foreach (var answer in proposed)
        {
            if (kept.ContainsKey(answer.Name) || answer.Path.Length > 200 || answer.Pattern is { Length: > 200 } || IsContactPath(answer.Path))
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

            var field = new JsonField { Path = answer.Path.Trim(), Pattern = answer.Pattern };
            if (samples.Any(s => JsonPaths.Values(s, field).Count > 0))
            {
                kept[answer.Name] = field;
            }
        }

        return kept;
    }

    private static bool IsContactPath(string path) =>
        path.Split('.', StringSplitOptions.RemoveEmptyEntries).Any(part => ApiRedaction.IsContact(part.Split('[')[0]));

    /// <summary>The answer for the AI: contact details removed, arrays cut to three items, long text cut.</summary>
    internal static string Sample(JsonElement element)
    {
        var node = ApiRedaction.Redact(element);
        Trim(node);
        var text = node.ToJsonString();
        return text.Length > MaxSampleChars ? text[..MaxSampleChars] : text;
    }

    private static void Trim(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (name, child) in obj.ToList())
                {
                    if (child is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 300)
                    {
                        obj[name] = text[..300] + "…";
                    }
                    else
                    {
                        Trim(child);
                    }
                }

                break;
            case JsonArray array:
                while (array.Count > 3)
                {
                    array.RemoveAt(array.Count - 1);
                }

                foreach (var child in array)
                {
                    Trim(child);
                }

                break;
        }
    }

    private static bool HasObjects(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Array => element.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.Object),
        JsonValueKind.Object => element.EnumerateObject().Any(p => HasObjects(p.Value)),
        _ => false,
    };

    private static JsonDocument? TryParse(byte[] body)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The request as shown to the AI: the key never appears in it.</summary>
    private static string WithoutKey(Uri url, ApiAuth? auth, string? key)
    {
        var text = auth?.Query is { } name ? ApiSource.WithQuery(url, name, "KEY").AbsoluteUri : url.AbsoluteUri;
        return string.IsNullOrEmpty(key) ? text : text.Replace(key, "KEY", StringComparison.Ordinal).Replace(Uri.EscapeDataString(key), "KEY", StringComparison.Ordinal);
    }

    private Task PauseAsync(ApiSourceConfig config, CancellationToken cancellationToken) =>
        config.DelayMs > 0 ? Task.Delay(TimeSpan.FromMilliseconds(config.DelayMs), time, cancellationToken) : Task.CompletedTask;

    private static IReadOnlyDictionary<string, JsonElement> Schema(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
}
