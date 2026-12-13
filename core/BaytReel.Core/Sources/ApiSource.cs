using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BaytReel.Core.Common;
using BaytReel.Core.Listings;
using BaytReel.Core.Verticals.RealEstate;
using BaytReel.Core.Security;

namespace BaytReel.Core.Sources;

/// <summary>How to read one field from a JSON item: a path (see <see cref="JsonPaths"/>) and an optional regex (group 1).</summary>
public sealed record JsonField
{
    public required string Path { get; init; }

    public string? Pattern { get; init; }
}

/// <summary>How the API takes its key: a header (most), "bearer" (Authorization: Bearer) or a query parameter.</summary>
public sealed record ApiAuth
{
    public string? Header { get; init; }

    public bool Bearer { get; init; }

    public string? Query { get; init; }
}

/// <summary>How to ask for page N: a query parameter or a path in the JSON body, numbered from <see cref="FirstPage"/>.</summary>
public sealed record ApiPaging
{
    /// <summary>"query" or "body".</summary>
    public required string In { get; init; }

    public required string Page { get; init; }

    public string? Size { get; init; }

    public int PageSize { get; init; } = 50;

    public int FirstPage { get; init; } = 1;
}

/// <summary>
/// Per-agency configuration of an API listing source (stored in <c>listing_sources.config</c>). An admin
/// gives only the address and the key; the first sync works out the rest with <see cref="ApiMapDetector"/>.
/// </summary>
public sealed record ApiSourceConfig
{
    /// <summary>The address that lists the listings.</summary>
    public required string Url { get; init; }

    public required List<string> AllowedHosts { get; init; }

    public int DelayMs { get; init; } = 1000;

    /// <summary>The agency's key, encrypted (<see cref="SecretProtector"/>); never returned or logged.</summary>
    public string? ApiKeyProtected { get; init; }

    public ApiAuth? Auth { get; init; }

    /// <summary>"GET" or "POST".</summary>
    public string Method { get; init; } = "GET";

    /// <summary>The JSON body sent with a POST (paging values are set into it).</summary>
    public JsonElement? Body { get; init; }

    public ApiPaging? Paging { get; init; }

    public int MaxPages { get; init; } = 2000;

    public int MaxListings { get; init; } = 20_000;

    /// <summary>Where the list of items is in the answer ("content.Data"); empty when the answer is the list.</summary>
    public string? ItemsPath { get; init; }

    public string IdPath { get; init; } = "id";

    /// <summary>One listing's full record, "{id}" replaced by its id; null when the list holds everything.</summary>
    public string? DetailUrl { get; init; }

    /// <summary>Where the record is in the detail answer ("content"); empty when the answer is the record.</summary>
    public string? DetailItemPath { get; init; }

    /// <summary>Core fields read from the list item (or, for <see cref="DetailFields"/>, from the detail record).</summary>
    public Dictionary<string, JsonField> Fields { get; init; } = [];

    public Dictionary<string, JsonField> DetailFields { get; init; } = [];

    public Dictionary<string, JsonField> Attributes { get; init; } = [];

    public Dictionary<string, string> DealTypeMap { get; init; } = [];

    public string DefaultCurrency { get; init; } = "USD";

    /// <summary>Added with its address only: the first sync works out the map.</summary>
    public static bool IsReaderSetUp(IReadOnlyDictionary<string, JsonElement> config) => config.ContainsKey("idPath");

    /// <summary>The settings an API source starts with, from the address and key an admin typed.</summary>
    public static Dictionary<string, JsonElement>? FromAddress(string? address, string? key, SecretProtector protector)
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

        var config = new Dictionary<string, JsonElement>
        {
            ["url"] = JsonSerializer.SerializeToElement(url.AbsoluteUri),
            ["allowedHosts"] = JsonSerializer.SerializeToElement(new[] { url.IdnHost.ToLowerInvariant() }),
        };
        if (!string.IsNullOrWhiteSpace(key))
        {
            config["apiKeyProtected"] = JsonSerializer.SerializeToElement(protector.Protect(key.Trim()));
        }

        return config;
    }

    public static ApiSourceConfig From(IReadOnlyDictionary<string, JsonElement> config) =>
        JsonSerializer.Deserialize<ApiSourceConfig>(JsonSerializer.Serialize(config, JsonDefaults.Options), JsonDefaults.Options)
        ?? throw new JsonException("Empty API source configuration.");
}

/// <summary>
/// Paths into JSON answers: "content.Data", "MediaFiles[].Url" (every element), "Photos[0]" (one).
/// Values are read as text; objects and arrays at the end of a path read nothing.
/// </summary>
public static partial class JsonPaths
{
    public static IEnumerable<JsonElement> Elements(JsonElement root, string? path)
    {
        IEnumerable<JsonElement> current = [root];
        if (string.IsNullOrWhiteSpace(path))
        {
            return current;
        }

        foreach (var part in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Segment().Match(part);
            if (!match.Success)
            {
                return [];
            }

            var name = match.Groups["name"].Value;
            var index = match.Groups["index"];
            current = current.SelectMany(e =>
            {
                var next = e;
                if (name.Length > 0)
                {
                    if (e.ValueKind != JsonValueKind.Object || !TryGetProperty(e, name, out next))
                    {
                        return [];
                    }
                }

                if (!index.Success)
                {
                    return [next];
                }

                if (next.ValueKind != JsonValueKind.Array)
                {
                    return [];
                }

                return index.Value.Length == 0
                    ? next.EnumerateArray().ToArray()
                    : int.Parse(index.Value, CultureInfo.InvariantCulture) < next.GetArrayLength() ? [next[int.Parse(index.Value, CultureInfo.InvariantCulture)]] : (IEnumerable<JsonElement>)[];
            }).ToList();
        }

        return current;
    }

    /// <summary>The non-empty text values at a path, with the field's pattern applied.</summary>
    public static List<string> Values(JsonElement root, JsonField field)
    {
        var values = new List<string>();
        foreach (var element in Elements(root, field.Path))
        {
            var value = element.ValueKind switch
            {
                JsonValueKind.String => element.GetString(),
                JsonValueKind.Number => element.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null,
            };
            value = value?.Trim();
            if (value is { Length: > 0 } && field.Pattern is not null)
            {
                var match = Regex.Match(value, field.Pattern, RegexOptions.None, TimeSpan.FromSeconds(1));
                value = match.Success ? (match.Groups.Count > 1 ? match.Groups[1].Value : match.Value).Trim() : null;
            }

            if (!string.IsNullOrEmpty(value))
            {
                values.Add(value);
            }
        }

        return values;
    }

    /// <summary>Sets a value at a dot path in a JSON object, creating objects on the way.</summary>
    public static void Set(JsonObject root, string path, JsonNode value)
    {
        var parts = path.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var current = root;
        foreach (var part in parts[..^1])
        {
            if (current[part] is not JsonObject next)
            {
                next = [];
                current[part] = next;
            }

            current = next;
        }

        current[parts[^1]] = value;
    }

    // Property names are matched exactly first, then ignoring case (APIs mix "Id" and "id").
    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"^(?<name>[^\[\]]*)(?:\[(?<index>\d*)\])?$")]
    private static partial Regex Segment();
}

/// <summary>
/// Reads listings from an agency's JSON API: pages through the list, optionally fetches each listing's
/// full record, and maps fields by JSON path. Polite (one call at a time, a delay between calls), every
/// call through <see cref="ISafeFetcher"/> to the API's own host. Contact details are never mapped,
/// and the raw item kept for debugging has them removed.
/// </summary>
public sealed class ApiSource(ISafeFetcher fetcher, SecretProtector protector, TimeProvider time) : IListingSource
{
    public ListingSourceKind Kind => ListingSourceKind.Api;

    public IReadOnlyList<string> Validate(IReadOnlyDictionary<string, JsonElement> config)
    {
        try
        {
            var parsed = ApiSourceConfig.From(config);
            return Uri.TryCreate(parsed.Url, UriKind.Absolute, out var url) && url.Scheme is "https" or "http"
                && parsed.AllowedHosts.Contains(url.IdnHost, StringComparer.OrdinalIgnoreCase)
                ? []
                : ["invalid_api_url"];
        }
        catch (JsonException)
        {
            return ["invalid_config"];
        }
    }

    public async IAsyncEnumerable<SourceRecord> ReadAsync(ListingSource source, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var config = ApiSourceConfig.From(source.Config);
        var key = config.ApiKeyProtected is null ? null : protector.Unprotect(config.ApiKeyProtected);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var lastPage = config.Paging is null ? config.FirstPage() : config.Paging.FirstPage + config.MaxPages - 1;
        for (var page = config.FirstPage(); page <= lastPage && seen.Count < config.MaxListings; page++)
        {
            await PauseAsync(config, cancellationToken);
            using var answer = await CallOrFatalAsync(ListRequest(config, key, page), config, cancellationToken);
            var items = JsonPaths.Elements(answer.RootElement, config.ItemsPath).SelectMany(ApiItems.Of).ToList();
            var added = 0;
            foreach (var item in items)
            {
                if (JsonPaths.Values(item, new JsonField { Path = config.IdPath }).FirstOrDefault() is not { } id || !seen.Add(id))
                {
                    continue;
                }

                added++;
                yield return await ReadItemAsync(config, key, id, item.Clone(), cancellationToken);
                if (seen.Count >= config.MaxListings)
                {
                    break;
                }
            }

            if (added == 0)
            {
                break;
            }
        }
    }

    private async Task<SourceRecord> ReadItemAsync(ApiSourceConfig config, string? key, string id, JsonElement item, CancellationToken cancellationToken)
    {
        JsonElement? detail = null;
        var url = config.DetailUrl?.Replace("{id}", Uri.EscapeDataString(id), StringComparison.Ordinal);
        if (url is not null)
        {
            await PauseAsync(config, cancellationToken);
            try
            {
                var result = await fetcher.SendAsync(HttpMethod.Get, Authorize(new Uri(url), config, key, out var headers), config.AllowedHosts, headers, null, cancellationToken);
                if (!result.IsSuccess)
                {
                    return new SourceFailure(url, $"http_{(int)result.Status}");
                }

                using var parsed = JsonDocument.Parse(result.Body);
                detail = JsonPaths.Elements(parsed.RootElement, config.DetailItemPath).FirstOrDefault().Clone();
            }
            catch (Exception ex) when (ex is FetchException or JsonException)
            {
                return new SourceFailure(url, ex is FetchException fetch ? fetch.Code : "invalid_json");
            }
        }

        var content = Map(item, detail, config);
        var raw = Encoding.UTF8.GetBytes(ApiRedaction.Redact(detail ?? item).ToJsonString());
        var pageUrl = content.SourceUrl ?? url ?? config.Url;
        return new SourceItemRecord(new SourceItem(id, pageUrl, Convert.ToHexStringLower(SHA256.HashData(raw)), content.Content), raw);
    }

    /// <summary>Maps an item (and its full record when there is one) to listing content.</summary>
    internal static (ListingContent Content, string? SourceUrl) Map(JsonElement item, JsonElement? detail, ApiSourceConfig config)
    {
        List<string> All(string field) =>
            detail is { } d && config.DetailFields.TryGetValue(field, out var fromDetail) && JsonPaths.Values(d, fromDetail) is { Count: > 0 } detailValues
                ? detailValues
                : config.Fields.TryGetValue(field, out var fromItem) ? JsonPaths.Values(item, fromItem) : [];
        string? One(string field) => All(field).FirstOrDefault();

        var (amount, currency) = WebsiteSource.ParsePrice(One("price"), config.DefaultCurrency);
        var dealType = One("dealType");
        if (dealType is not null)
        {
            dealType = config.DealTypeMap.FirstOrDefault(kv => kv.Key.Equals(dealType, StringComparison.OrdinalIgnoreCase)).Value ?? dealType;
        }

        // The agency's own field wins; without one, the title's words (never a default).
        dealType ??= RealEstateDealType.FromWords(One("title"));

        var attributes = new Dictionary<string, JsonElement>();
        foreach (var (name, field) in config.Attributes)
        {
            var value = (detail is { } d ? JsonPaths.Values(d, field).FirstOrDefault() : null) ?? JsonPaths.Values(item, field).FirstOrDefault();
            if (value is not null)
            {
                attributes[name] = JsonSerializer.SerializeToElement(value);
            }
        }

        var photos = All("photos").Where(p => Uri.TryCreate(p, UriKind.Absolute, out var u) && u.Scheme is "https" or "http").Distinct().ToList();
        var content = new ListingContent
        {
            Ref = One("ref"),
            DealType = dealType,
            Category = One("category"),
            Title = One("title"),
            Description = One("description"),
            PriceAmount = amount,
            PriceCurrency = amount is null ? null : currency,
            PricePeriod = WebsiteSource.PeriodFor(amount, dealType),
            Location = One("location"),
            Attributes = attributes,
            PhotoUrls = photos,
        };
        var link = One("url");
        return (content, link is not null && Uri.TryCreate(link, UriKind.Absolute, out var parsed) && parsed.Scheme is "https" or "http" ? parsed.AbsoluteUri : null);
    }

    internal static ApiCall ListRequest(ApiSourceConfig config, string? key, int page)
    {
        var url = new Uri(config.Url);
        JsonObject? body = config.Method == "POST"
            ? config.Body is { ValueKind: JsonValueKind.Object } template ? JsonNode.Parse(template.GetRawText())!.AsObject() : []
            : null;
        if (config.Paging is { } paging)
        {
            if (paging.In == "body" && body is not null)
            {
                JsonPaths.Set(body, paging.Page, page);
                if (paging.Size is not null)
                {
                    JsonPaths.Set(body, paging.Size, paging.PageSize);
                }
            }
            else
            {
                url = WithQuery(url, paging.Page, page.ToString(CultureInfo.InvariantCulture));
                if (paging.Size is not null)
                {
                    url = WithQuery(url, paging.Size, paging.PageSize.ToString(CultureInfo.InvariantCulture));
                }
            }
        }

        url = Authorize(url, config, key, out var headers);
        return new ApiCall(config.Method == "POST" ? HttpMethod.Post : HttpMethod.Get, url, headers, body is null ? null : Encoding.UTF8.GetBytes(body.ToJsonString()));
    }

    internal static Uri Authorize(Uri url, ApiSourceConfig config, string? key, out Dictionary<string, string> headers) =>
        Authorize(url, config.Auth, key, out headers);

    internal static Uri Authorize(Uri url, ApiAuth? auth, string? key, out Dictionary<string, string> headers)
    {
        headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (key is null || auth is null)
        {
            return url;
        }

        if (auth.Bearer)
        {
            headers["Authorization"] = "Bearer " + key;
        }
        else if (auth.Header is not null)
        {
            headers[auth.Header] = key;
        }
        else if (auth.Query is not null)
        {
            return WithQuery(url, auth.Query, key);
        }

        return url;
    }

    internal static Uri WithQuery(Uri url, string name, string value)
    {
        var query = System.Web.HttpUtility.ParseQueryString(url.Query);
        query[name] = value;
        return new UriBuilder(url) { Query = query.ToString() }.Uri;
    }

    private async Task<JsonDocument> CallOrFatalAsync(ApiCall call, ApiSourceConfig config, CancellationToken cancellationToken)
    {
        try
        {
            var result = await fetcher.SendAsync(call.Method, call.Url, config.AllowedHosts, call.Headers, call.Body, cancellationToken);
            if (!result.IsSuccess)
            {
                throw new SourceFatalException("index_unavailable", $"The API answered {(int)result.Status}.");
            }

            return JsonDocument.Parse(result.Body);
        }
        catch (FetchException ex)
        {
            throw new SourceFatalException("index_unavailable", $"The API couldn't be read ({ex.Code}).", ex);
        }
        catch (JsonException ex)
        {
            throw new SourceFatalException("index_unavailable", "The API didn't answer with JSON.", ex);
        }
    }

    private Task PauseAsync(ApiSourceConfig config, CancellationToken cancellationToken) =>
        config.DelayMs > 0 ? Task.Delay(TimeSpan.FromMilliseconds(config.DelayMs), time, cancellationToken) : Task.CompletedTask;
}

internal static class ApiItems
{
    /// <summary>The items at the items path: the elements of an array, or the one object.</summary>
    public static IEnumerable<JsonElement> Of(JsonElement element) =>
        element.ValueKind == JsonValueKind.Array ? element.EnumerateArray().ToList() : [element];
}

internal sealed record ApiCall(HttpMethod Method, Uri Url, Dictionary<string, string> Headers, byte[]? Body);

internal static class ApiSourceConfigExtensions
{
    public static int FirstPage(this ApiSourceConfig config) => config.Paging?.FirstPage ?? 1;
}

/// <summary>
/// Removes contact details from API items before they are stored or shown to the AI: properties whose
/// name says agent, owner, contact, phone, email and the like are dropped, and phone numbers and emails
/// left in other text are masked.
/// </summary>
public static partial class ApiRedaction
{
    public static JsonNode Redact(JsonElement element) => Redact(JsonNode.Parse(element.GetRawText()))!;

    private static JsonNode? Redact(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var name in obj.Select(p => p.Key).ToList())
                {
                    if (IsContact(name))
                    {
                        obj.Remove(name);
                    }
                    else if (obj[name] is JsonValue)
                    {
                        obj[name] = Redact(obj[name]);
                    }
                    else
                    {
                        Redact(obj[name]);
                    }
                }

                return obj;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue)
                    {
                        array[i] = Redact(array[i]);
                    }
                    else
                    {
                        Redact(array[i]);
                    }
                }

                return array;
            case JsonValue value when value.TryGetValue<string>(out var text):
                return JsonValue.Create(ReaderMapDetector.MaskContacts(text));
            default:
                return node?.DeepClone();
        }
    }

    /// <summary>Property names (or path segments) that hold people's contact details.</summary>
    public static bool IsContact(string name) => ContactName().IsMatch(name);

    [GeneratedRegex(@"agent|owner|contact|phone|mobile|whatsapp|email|e_mail|user|createdby|modifiedby|fullname|firstname|lastname|address|latitude|longitude|^lat$|^lng$|^lon$|broker|seller|landlord", RegexOptions.IgnoreCase)]
    private static partial Regex ContactName();
}
