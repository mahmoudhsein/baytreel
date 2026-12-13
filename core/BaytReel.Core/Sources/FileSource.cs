using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Listings;
using BaytReel.Core.Verticals.RealEstate;
using BaytReel.Core.Storage;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Sources;

public sealed class FileSourceOptions
{
    public const string SectionName = "FileSource";

    /// <summary>Largest import file accepted (an 8,600-listing file is about 25 MB).</summary>
    public long MaxBytes { get; set; } = 100 * 1024 * 1024;

    /// <summary>A file that holds fewer rows than its header announces, beyond this share, is incomplete.</summary>
    public double ShortTolerance { get; set; } = 0.02;
}

/// <summary>Per-source settings of a file source (stored in <c>listing_sources.config</c>); all optional.</summary>
public sealed record FileSourceConfig
{
    /// <summary>The file's words for deal types → the vertical's: {"Rental": "rent"}.</summary>
    public Dictionary<string, string> DealTypeMap { get; init; } = [];

    /// <summary>Used when a price shows no currency.</summary>
    public string DefaultCurrency { get; init; } = "USD";

    public static FileSourceConfig From(IReadOnlyDictionary<string, JsonElement> config) =>
        config.Count == 0
            ? new FileSourceConfig()
            : JsonSerializer.Deserialize<FileSourceConfig>(JsonSerializer.Serialize(config, JsonDefaults.Options), JsonDefaults.Options)
              ?? new FileSourceConfig();
}

/// <summary>First line of an import file (docs/listing-import-format.md).</summary>
public sealed record ImportHeader
{
    public const string FormatV1 = "baytreel.listings.v1";

    public string? Format { get; init; }

    /// <summary>The producer read the whole source (every index page); false for a sample.</summary>
    public bool Complete { get; init; }

    /// <summary>How many listings the source said it had, when known.</summary>
    public int? Expected { get; init; }
}

/// <summary>One row of an import file: a listing, or (with <see cref="Error"/>) a listing the producer couldn't read.</summary>
public sealed record ImportRow
{
    public string? ExternalId { get; init; }

    public string? Url { get; init; }

    public string? Error { get; init; }

    public string? Ref { get; init; }

    public string? DealType { get; init; }

    public string? Category { get; init; }

    public string? Title { get; init; }

    public string? Description { get; init; }

    /// <summary>"USD 250,000", "$1,200" or a number.</summary>
    public JsonElement? Price { get; init; }

    public string? Currency { get; init; }

    public string? Location { get; init; }

    public List<string>? Photos { get; init; }

    /// <summary>Vertical attributes by name; the vertical schema drops what it doesn't know.</summary>
    public Dictionary<string, JsonElement>? Attributes { get; init; }
}

/// <summary>
/// Reads the source's current import file (JSON Lines in the BaytReel import format) from object
/// storage. Any producer can write the format: the pilot render reader, a CSV converter, a CRM
/// export. The file holds only listing fields, so contact details never reach the platform.
/// </summary>
public sealed class FileSource(IObjectStorage storage, IOptions<FileSourceOptions> options) : IListingSource
{
    private const int MaxLineLength = 256 * 1024;

    public ListingSourceKind Kind => ListingSourceKind.File;

    public IReadOnlyList<string> Validate(IReadOnlyDictionary<string, JsonElement> config)
    {
        try
        {
            _ = FileSourceConfig.From(config);
            return [];
        }
        catch (JsonException)
        {
            return ["invalid_config"];
        }
    }

    public async IAsyncEnumerable<SourceRecord> ReadAsync(ListingSource source, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (source.CurrentFileKey is null)
        {
            throw new SourceFatalException("no_file", "No file has been uploaded for this source.");
        }

        var config = FileSourceConfig.From(source.Config);
        await using var stream = await storage.OpenReadAsync(source.CurrentFileKey, cancellationToken)
            ?? throw new SourceFatalException("file_missing", "The uploaded file is no longer in storage.");
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var header = ParseHeader(await reader.ReadLineAsync(cancellationToken));
        var rows = 0;
        var seen = new HashSet<string>();
        var number = 1;
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            number++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            rows++;
            yield return ToRecord(line, number, config, seen);
        }

        if (!header.Complete)
        {
            throw new SourceFatalException("file_partial", "The file says it doesn't hold the whole source.");
        }

        if (header.Expected is > 0 and var expected && rows < expected * (1 - options.Value.ShortTolerance))
        {
            throw new SourceFatalException("file_short", $"The file holds {rows} rows; its header announced {expected}.");
        }
    }

    /// <summary>Reads the header line; used on upload too, so a wrong file is refused before any sync.</summary>
    public static ImportHeader ParseHeader(string? line)
    {
        ImportHeader? header = null;
        try
        {
            header = line is null ? null : JsonSerializer.Deserialize<ImportHeader>(line, JsonDefaults.Options);
        }
        catch (JsonException)
        {
        }

        return header?.Format == ImportHeader.FormatV1
            ? header
            : throw new SourceFatalException("file_format", $"The first line must be a {ImportHeader.FormatV1} header.");
    }

    private static SourceRecord ToRecord(string line, int number, FileSourceConfig config, HashSet<string> seen)
    {
        var where = $"line {number}";
        if (line.Length > MaxLineLength)
        {
            return new SourceFailure(where, "line_too_long");
        }

        ImportRow? row;
        try
        {
            row = JsonSerializer.Deserialize<ImportRow>(line, JsonDefaults.Options);
        }
        catch (JsonException)
        {
            return new SourceFailure(where, "invalid_line");
        }

        var externalId = row?.ExternalId?.Trim();
        if (row is null || string.IsNullOrEmpty(externalId) || externalId.Length > 500)
        {
            return new SourceFailure(where, "no_external_id");
        }

        where = row.Url is { Length: <= 2000 } url && Uri.TryCreate(url, UriKind.Absolute, out _) ? url : $"{where} ({Short(externalId)})";
        if (row.Error is not null)
        {
            return new SourceFailure(where, "producer_" + Code(row.Error));
        }

        if (!seen.Add(externalId))
        {
            return new SourceFailure(where, "duplicate_external_id");
        }

        var priceText = row.Price switch
        {
            { ValueKind: JsonValueKind.Number } n => n.GetRawText(),
            { ValueKind: JsonValueKind.String } s => s.GetString(),
            _ => null,
        };
        var (amount, currency) = WebsiteSource.ParsePrice(priceText, row.Currency ?? config.DefaultCurrency);
        var dealType = Clean(row.DealType);
        if (dealType is not null)
        {
            dealType = config.DealTypeMap.FirstOrDefault(kv => kv.Key.Equals(dealType, StringComparison.OrdinalIgnoreCase)).Value ?? dealType;
        }

        // The file's own column wins; without one, the title's words (never a default).
        dealType ??= RealEstateDealType.FromWords(Clean(row.Title));

        var content = new ListingContent
        {
            Ref = Clean(row.Ref),
            DealType = dealType,
            Category = Clean(row.Category),
            Title = Clean(row.Title),
            Description = row.Description?.Trim() is { Length: > 0 } d ? d : null,
            PriceAmount = amount,
            PriceCurrency = amount is null ? null : currency,
            PricePeriod = WebsiteSource.PeriodFor(amount, dealType),
            Location = Clean(row.Location),
            Attributes = row.Attributes?
                .Where(kv => kv.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                .ToDictionary(kv => kv.Key, kv => kv.Value) ?? [],
            PhotoUrls = (row.Photos ?? [])
                .Where(p => Uri.TryCreate(p, UriKind.Absolute, out var u) && u.Scheme is "https" or "http")
                .Distinct()
                .ToList(),
        };
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(line)));
        return new SourceItemRecord(new SourceItem(externalId, row.Url is { Length: <= 2000 } ? row.Url : null, hash, content), Raw: null);
    }

    private static string? Clean(string? value) =>
        value is null ? null : string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) is { Length: > 0 } s ? s : null;

    private static string Short(string value) => value.Length <= 40 ? value : value[..40];

    /// <summary>A short, safe code from the producer's error text (never stored verbatim).</summary>
    private static string Code(string error)
    {
        var word = new string(error.TakeWhile(c => char.IsLetterOrDigit(c) || c == '_').Take(30).ToArray()).ToLowerInvariant();
        return word.Length > 0 ? word : "error";
    }
}
