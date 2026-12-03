using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Sources;

public sealed class FetcherOptions
{
    public const string SectionName = "Fetcher";

    public string UserAgent { get; set; } = "BaytReelBot/1.0 (+https://baytreel.com/bot)";

    public int MaxBytes { get; set; } = 5 * 1024 * 1024;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    public int MaxRedirects { get; set; } = 5;
}

/// <param name="Headers">The response headers, only for <see cref="SafeFetcher.GetForPageAsync"/> (a rendered page's own requests).</param>
public sealed record FetchResult(Uri Url, HttpStatusCode Status, string? ContentType, byte[] Body, IReadOnlyList<KeyValuePair<string, string>>? Headers = null)
{
    public bool IsSuccess => (int)Status is >= 200 and < 300;

    public string Text => System.Text.Encoding.UTF8.GetString(Body);
}

/// <summary>A fetch the fetcher refused or couldn't complete. <see cref="Code"/> is stored on the sync run.</summary>
public sealed class FetchException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>"host_not_allowed", "blocked_address", "bad_url", "too_many_redirects", "too_large", "timeout", "network".</summary>
    public string Code { get; } = code;
}

/// <summary>
/// The only way the platform reads other websites (architecture §4.5, "Fetching safely"): http(s) on
/// ports 80/443, hosts on the caller's allow-list only, every resolved address checked against
/// private, loopback, link-local and metadata ranges before connecting (and again for each redirect),
/// size and time limits, no cookies, no credentials, no proxy.
/// </summary>
public interface ISafeFetcher
{
    /// <exception cref="FetchException">Refused or failed; HTTP error statuses are returned, not thrown.</exception>
    Task<FetchResult> GetAsync(Uri url, IReadOnlyCollection<string> allowedHosts, CancellationToken cancellationToken);

    /// <summary>
    /// A call to an agency's listings API: allow-listed hosts only, the given headers (such as its key)
    /// and an optional JSON body. Response headers are not returned.
    /// </summary>
    /// <exception cref="FetchException">Refused or failed; HTTP error statuses are returned, not thrown.</exception>
    Task<FetchResult> SendAsync(
        HttpMethod method, Uri url, IReadOnlyCollection<string> allowedHosts, IReadOnlyDictionary<string, string> headers, byte[]? jsonBody,
        CancellationToken cancellationToken);
}

public sealed class SafeFetcher : ISafeFetcher, IDisposable
{
    private readonly HttpClient _client;
    private readonly FetcherOptions _options;
    private readonly bool _anyPort;

    public SafeFetcher(IOptions<FetcherOptions> options)
        : this(options.Value, IsBlockedAddress)
    {
    }

    /// <param name="isBlocked">Tests pass a predicate that lets their loopback server through.</param>
    /// <param name="anyPortForTests">Tests' loopback server runs on a random port.</param>
    internal SafeFetcher(FetcherOptions options, Func<IPAddress, bool> isBlocked, bool anyPortForTests = false)
    {
        _options = options;
        _anyPort = anyPortForTests;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            Credentials = null,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = async (context, cancellationToken) =>
            {
                var host = context.DnsEndPoint.Host;
                var addresses = IPAddress.TryParse(host, out var literal)
                    ? [literal]
                    : await Dns.GetHostAddressesAsync(host, cancellationToken);
                // Refuse if any address is internal, so DNS answers can't mix in a private one.
                if (addresses.Length == 0 || addresses.Any(isBlocked))
                {
                    throw new FetchException("blocked_address", $"{host} resolves to an address that may not be fetched.");
                }

                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        _client = new HttpClient(handler) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    }

    public Task<FetchResult> GetAsync(Uri url, IReadOnlyCollection<string> allowedHosts, CancellationToken cancellationToken) =>
        FetchAsync(url, u => CheckUrl(u, allowedHosts), null, cancellationToken);

    public async Task<FetchResult> SendAsync(
        HttpMethod method, Uri url, IReadOnlyCollection<string> allowedHosts, IReadOnlyDictionary<string, string> headers, byte[]? jsonBody,
        CancellationToken cancellationToken)
    {
        var all = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase) { ["accept"] = "application/json" };
        if (jsonBody is not null)
        {
            all["content-type"] = "application/json";
        }

        var result = await FetchAsync(url, u => CheckUrl(u, allowedHosts), all, cancellationToken, method, jsonBody, passAllHeaders: true);
        return result with { Headers = null };
    }

    /// <summary>
    /// A request a page makes while it is being rendered (its scripts, styles and data calls, which
    /// may be a POST of search filters). Any public host may be asked, since sites load their listings
    /// from an API or CDN of their own, but the same address, port, size and time limits apply, and
    /// the page's headers (such as an API key the site's own script sends) are passed on. The response
    /// headers come back for the browser.
    /// </summary>
    public Task<FetchResult> SendForPageAsync(
        HttpMethod method, Uri url, IReadOnlyDictionary<string, string> headers, byte[]? body, CancellationToken cancellationToken) =>
        FetchAsync(url, CheckPublicUrl, headers, cancellationToken, method, body);

    private static readonly HashSet<string> PassedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "accept", "accept-language", "authorization", "content-type", "origin", "referer", "apikey", "api-key",
    };

    private async Task<FetchResult> FetchAsync(
        Uri url, Action<Uri> check, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken,
        HttpMethod? method = null, byte[]? body = null, bool passAllHeaders = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Timeout);
        var current = url;
        try
        {
            for (var redirects = 0; ; redirects++)
            {
                check(current);
                using var request = new HttpRequestMessage(method ?? HttpMethod.Get, current);
                request.Headers.UserAgent.ParseAdd(_options.UserAgent);
                if (headers is null)
                {
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.8));
                }
                else
                {
                    foreach (var (name, value) in headers)
                    {
                        if (name.Equals("content-type", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (passAllHeaders
                            ? name is not ("host" or "cookie" or "content-length" or "user-agent")
                            : PassedHeaders.Contains(name) || name.StartsWith("x-", StringComparison.OrdinalIgnoreCase))
                        {
                            request.Headers.TryAddWithoutValidation(name, value);
                        }
                    }

                    if (body is not null)
                    {
                        request.Content = new ByteArrayContent(body);
                        if (headers.FirstOrDefault(h => h.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase)).Value is { } contentType)
                        {
                            request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
                        }
                    }
                }

                using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
                {
                    if (redirects >= _options.MaxRedirects)
                    {
                        throw new FetchException("too_many_redirects", $"More than {_options.MaxRedirects} redirects.");
                    }

                    current = location.IsAbsoluteUri ? location : new Uri(current, location);
                    method = null; // a redirect is followed with a GET
                    body = null;
                    continue;
                }

                if (response.Content.Headers.ContentLength > _options.MaxBytes)
                {
                    throw new FetchException("too_large", "The response is larger than the limit.");
                }

                var received = await ReadLimitedAsync(response.Content, timeout.Token);
                var responseHeaders = headers is null
                    ? null
                    : response.Headers.Concat(response.Content.Headers)
                        .Where(h => h.Key is not ("Content-Length" or "Content-Encoding" or "Transfer-Encoding" or "Set-Cookie" or "Connection"))
                        .Select(h => KeyValuePair.Create(h.Key, string.Join(", ", h.Value)))
                        .ToList();
                return new FetchResult(current, response.StatusCode, response.Content.Headers.ContentType?.MediaType, received, responseHeaders);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new FetchException("timeout", $"No complete answer within {_options.Timeout.TotalSeconds:0} s.");
        }
        catch (HttpRequestException ex) when (ex.InnerException is FetchException inner)
        {
            throw inner;
        }
        catch (HttpRequestException ex)
        {
            throw new FetchException("network", "The request failed.", ex);
        }
    }

    private void CheckUrl(Uri url, IReadOnlyCollection<string> allowedHosts)
    {
        CheckPublicUrl(url);
        if (!allowedHosts.Contains(url.IdnHost, StringComparer.OrdinalIgnoreCase))
        {
            throw new FetchException("host_not_allowed", $"{url.IdnHost} isn't on the source's allow-list.");
        }
    }

    /// <summary>Plain http(s) on the usual ports; private addresses are refused when connecting.</summary>
    private void CheckPublicUrl(Uri url)
    {
        if (!url.IsAbsoluteUri || (url.Scheme != Uri.UriSchemeHttps && url.Scheme != Uri.UriSchemeHttp) || !string.IsNullOrEmpty(url.UserInfo))
        {
            throw new FetchException("bad_url", "Only plain http(s) URLs may be fetched.");
        }

        if (!_anyPort && !url.IsDefaultPort && url.Port is not (80 or 443))
        {
            throw new FetchException("bad_url", "Only ports 80 and 443 may be fetched.");
        }
    }

    private async Task<byte[]> ReadLimitedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > _options.MaxBytes)
            {
                throw new FetchException("too_large", "The response is larger than the limit.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>Loopback, private, shared, link-local (cloud metadata), multicast, reserved and unspecified addresses.</summary>
    public static bool IsBlockedAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.Broadcast))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] switch
            {
                0 or 10 or 127 => true,
                100 => b[1] is >= 64 and <= 127,          // 100.64/10 shared address space
                169 => b[1] == 254,                       // link-local, incl. 169.254.169.254 metadata
                172 => b[1] is >= 16 and <= 31,
                192 => (b[1] == 168) || (b[1] == 0 && b[2] is 0 or 2), // private, IETF, TEST-NET-1
                198 => b[1] is 18 or 19 || (b[1] == 51 && b[2] == 100),
                203 => b[1] == 0 && b[2] == 113,
                >= 224 => true,                           // multicast and reserved
                _ => false,
            };
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = address.GetAddressBytes();
            return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast
                || (b[0] & 0xFE) == 0xFC                  // fc00::/7 unique local
                || (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8) // documentation
                || (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B); // NAT64 can reach IPv4 internals
        }

        return true;
    }

    public void Dispose() => _client.Dispose();
}
