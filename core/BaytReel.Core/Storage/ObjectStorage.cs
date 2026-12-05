using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using BaytReel.Core.Tenancy;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Storage;

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>S3 endpoint the hosts talk to: SeaweedFS locally, Cloudflare R2 in production.</summary>
    [Required]
    public string ServiceUrl { get; set; } = "";

    /// <summary>Endpoint browsers use, when it differs; pre-signed URLs are signed for this host.</summary>
    public string? PublicServiceUrl { get; set; }

    /// <summary>"auto" for Cloudflare R2.</summary>
    public string Region { get; set; } = "auto";

    [Required]
    public string Bucket { get; set; } = "";

    [Required]
    public string AccessKey { get; set; } = "";

    [Required]
    public string SecretKey { get; set; } = "";

    /// <summary>Downloads are short-lived (architecture §9).</summary>
    public TimeSpan PresignedUrlLifetime { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Development: create the bucket on startup if it doesn't exist.</summary>
    public bool CreateBucketOnStartup { get; set; }
}

/// <summary>Builds keys of the form <c>agencies/{agencyId}/{module}/{...}</c> (architecture §4.10).</summary>
public static partial class StorageKeys
{
    public static string For(Guid agencyId, string module, params string[] parts)
    {
        if (!SegmentPattern().IsMatch(module) || parts.Length == 0 || parts.Any(p => !SegmentPattern().IsMatch(p)))
        {
            throw new ArgumentException("Key segments are letters, digits, '.', '_' and '-' only.");
        }

        return $"agencies/{agencyId:D}/{module}/{string.Join('/', parts)}";
    }

    /// <summary>The agency a key belongs to, or null when the key isn't a well-formed agency key.</summary>
    public static Guid? AgencyOf(string key)
    {
        var match = KeyPattern().Match(key);
        return match.Success && Guid.TryParse(match.Groups["agency"].Value, out var id) ? id : null;
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,199}$")]
    private static partial Regex SegmentPattern();

    [GeneratedRegex(@"^agencies/(?<agency>[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})/[A-Za-z0-9][A-Za-z0-9._-]*(/[A-Za-z0-9][A-Za-z0-9._-]*)+$")]
    private static partial Regex KeyPattern();
}

/// <summary>
/// Object storage for the current tenant. Every key must belong to the tenant's agency
/// (<see cref="StorageKeys"/>), so one agency can never sign a URL for another's file. Large files
/// never pass through the API: browsers PUT and GET through pre-signed URLs.
/// </summary>
public interface IObjectStorage
{
    string PresignPut(string key, string contentType);

    /// <summary>A short-lived download URL. Issue it only after an access check.</summary>
    /// <param name="downloadName">When set, the browser saves the file under this name (plain ASCII) instead of showing it.</param>
    string PresignGet(string key, string? downloadName = null);

    /// <summary>For the worker (scraped photos, exports); small files only.</summary>
    Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken);

    /// <returns>The object's bytes, or null if it doesn't exist.</returns>
    Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken);

    /// <summary>Size in bytes, or null if the object doesn't exist.</summary>
    Task<long?> GetSizeAsync(string key, CancellationToken cancellationToken);

    Task DeleteAsync(IEnumerable<string> keys, CancellationToken cancellationToken);
}

/// <summary>Scoped: checks keys against the tenant, then uses the shared S3 client.</summary>
internal sealed class TenantObjectStorage(S3Store store, ITenantContext tenant) : IObjectStorage
{
    public string PresignPut(string key, string contentType) => store.PresignPut(Check(key), contentType);

    public string PresignGet(string key, string? downloadName = null) => store.PresignGet(Check(key), downloadName);

    public Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken) =>
        store.PutAsync(Check(key), content, contentType, cancellationToken);

    public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken) =>
        store.OpenReadAsync(Check(key), cancellationToken);

    public Task<long?> GetSizeAsync(string key, CancellationToken cancellationToken) =>
        store.GetSizeAsync(Check(key), cancellationToken);

    public Task DeleteAsync(IEnumerable<string> keys, CancellationToken cancellationToken) =>
        store.DeleteAsync(keys.Select(Check).ToList(), cancellationToken);

    private string Check(string key)
    {
        var current = tenant.AgencyId
            ?? throw new InvalidOperationException("Object storage is used for an agency; the tenant isn't set.");
        if (StorageKeys.AgencyOf(key) != current)
        {
            throw new InvalidOperationException("The storage key doesn't belong to the current agency.");
        }

        return key;
    }
}

/// <summary>The S3 client (as homereel's S3VideoStorage). Singleton; no tenant checks of its own.</summary>
internal sealed partial class S3Store : IDisposable
{
    private readonly StorageOptions _options;
    private readonly AmazonS3Client _client;
    private readonly AmazonS3Client _presigner;
    private readonly TimeProvider _time;

    public S3Store(IOptions<StorageOptions> options, TimeProvider time)
    {
        _options = options.Value;
        _time = time;
        _client = CreateClient(_options.ServiceUrl);
        _presigner = string.IsNullOrWhiteSpace(_options.PublicServiceUrl) ? _client : CreateClient(_options.PublicServiceUrl);
    }

    private AmazonS3Client CreateClient(string serviceUrl) => new(
        new BasicAWSCredentials(_options.AccessKey, _options.SecretKey),
        new AmazonS3Config
        {
            ServiceURL = serviceUrl,
            AuthenticationRegion = _options.Region,
            ForcePathStyle = true,
            // R2 and SeaweedFS don't support the newer default CRC checksums.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        });

    public string PresignPut(string key, string contentType) =>
        Presign(new GetPreSignedUrlRequest { BucketName = _options.Bucket, Key = key, Verb = HttpVerb.PUT, ContentType = contentType });

    public string PresignGet(string key, string? downloadName = null)
    {
        var request = new GetPreSignedUrlRequest { BucketName = _options.Bucket, Key = key, Verb = HttpVerb.GET };
        if (downloadName is not null)
        {
            if (!SafeDownloadName().IsMatch(downloadName))
            {
                throw new ArgumentException("Download names are letters, digits, '.', '_' and '-' only.", nameof(downloadName));
            }

            request.ResponseHeaderOverrides.ContentDisposition = $"attachment; filename=\"{downloadName}\"";
        }

        return Presign(request);
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$")]
    private static partial Regex SafeDownloadName();

    public async Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken) =>
        await _client.PutObjectAsync(
            new PutObjectRequest
            {
                BucketName = _options.Bucket,
                Key = key,
                InputStream = content,
                ContentType = contentType,
                AutoCloseStream = false,
                // R2 answers "STREAMING-AWS4-HMAC-SHA256-PAYLOAD not implemented" to chunked signing; SeaweedFS (tests) accepts both.
                UseChunkEncoding = false,
            },
            cancellationToken);

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _client.GetObjectAsync(_options.Bucket, key, cancellationToken);
            var copy = new MemoryStream();
            await response.ResponseStream.CopyToAsync(copy, cancellationToken);
            copy.Position = 0;
            return copy;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<long?> GetSizeAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            var metadata = await _client.GetObjectMetadataAsync(_options.Bucket, key, cancellationToken);
            return metadata.ContentLength;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>
    /// Deletes every object under an agency folder such as <c>agencies/{id}/sync/{run}/</c>; returns
    /// how many were deleted. Platform code only (retention), so the prefix must name an agency.
    /// </summary>
    public async Task<int> DeleteFolderAsync(string prefix, CancellationToken cancellationToken)
    {
        if (!prefix.EndsWith('/') || StorageKeys.AgencyOf(prefix + "x") is null || prefix.Count(c => c == '/') < 4)
        {
            throw new ArgumentException("Only a folder inside an agency's module can be deleted.", nameof(prefix));
        }

        return await DeletePrefixAsync(prefix, cancellationToken);
    }

    /// <summary>Deletes every file of an agency (<c>agencies/{id}/</c>), for deleting the agency itself.</summary>
    public Task<int> DeleteAgencyFolderAsync(Guid agencyId, CancellationToken cancellationToken) =>
        DeletePrefixAsync($"agencies/{agencyId:D}/", cancellationToken);

    private async Task<int> DeletePrefixAsync(string prefix, CancellationToken cancellationToken)
    {
        var deleted = 0;
        string? token = null;
        do
        {
            var page = await _client.ListObjectsV2Async(
                new ListObjectsV2Request { BucketName = _options.Bucket, Prefix = prefix, ContinuationToken = token, MaxKeys = 1000 },
                cancellationToken);
            var keys = (page.S3Objects ?? []).Select(o => o.Key).ToList();
            await DeleteAsync(keys, cancellationToken);
            deleted += keys.Count;
            token = page.IsTruncated == true ? page.NextContinuationToken : null;
        }
        while (token is not null);

        return deleted;
    }

    public async Task DeleteAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        if (keys.Count > 0)
        {
            await _client.DeleteObjectsAsync(
                new DeleteObjectsRequest { BucketName = _options.Bucket, Objects = keys.Select(k => new KeyVersion { Key = k }).ToList() },
                cancellationToken);
        }
    }

    public async Task EnsureBucketExistsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _client.PutBucketAsync(new PutBucketRequest { BucketName = _options.Bucket }, cancellationToken);
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists")
        {
        }
    }

    private string Presign(GetPreSignedUrlRequest request)
    {
        request.Expires = _time.GetUtcNow().Add(_options.PresignedUrlLifetime).UtcDateTime;
        // The SDK defaults to https; local storage runs on plain http.
        request.Protocol = _presigner.Config.ServiceURL?.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true
            ? Protocol.HTTP
            : Protocol.HTTPS;
        return _presigner.GetPreSignedURL(request);
    }

    public void Dispose()
    {
        _client.Dispose();
        if (!ReferenceEquals(_presigner, _client))
        {
            _presigner.Dispose();
        }
    }
}

/// <summary>Development: creates the bucket when <see cref="StorageOptions.CreateBucketOnStartup"/> is set.</summary>
internal sealed class StorageStartup(S3Store store, IOptions<StorageOptions> options) : Microsoft.Extensions.Hosting.IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) =>
        options.Value.CreateBucketOnStartup ? store.EnsureBucketExistsAsync(cancellationToken) : Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
