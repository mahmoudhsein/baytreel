using System.Collections.Concurrent;
using System.Net;
using System.Text;
using BaytReel.Core.Sources;

namespace BaytReel.Core.Tests.Infrastructure;

/// <summary>
/// Serves pages from memory in place of <see cref="SafeFetcher"/>, with the same allow-list check, and
/// in place of the worker's browser: <see cref="Rendered"/> pages are what a page shows after its
/// JavaScript ran (requests to those are recorded as "render:" + URL).
/// </summary>
public sealed class FakeWebsite : ISafeFetcher, IPageRenderer
{
    private readonly ConcurrentDictionary<string, (HttpStatusCode Status, string Body)> _pages = new();
    private readonly ConcurrentDictionary<string, string> _rendered = new();
    private readonly ConcurrentDictionary<string, string> _renderFailures = new();

    /// <summary>Whether this fake "has a browser"; off, like the API host.</summary>
    public bool CanRender { get; set; }

    public bool IsAvailable => CanRender;

    public ConcurrentQueue<string> Requested { get; } = new();

    /// <summary>Called with each plain request, before it is answered (a test can cut a sync off there).</summary>
    public Action<Uri>? OnGet { get; set; }

    public void Page(string url, string body, HttpStatusCode status = HttpStatusCode.OK) => _pages[url] = (status, body);

    public void Remove(string url) => _pages.TryRemove(url, out _);

    public void Rendered(string url, string body) => _rendered[url] = body;

    /// <summary>Opening this page in the browser fails with the given fetch code (for example "timeout").</summary>
    public void RenderFails(string url, string code) => _renderFailures[url] = code;

    /// <summary>Answers API calls (method, URL, headers, body) in place of an agency's listings API.</summary>
    public Func<HttpMethod, Uri, IReadOnlyDictionary<string, string>, string?, (HttpStatusCode Status, string Body)>? Api { get; set; }

    public Task<FetchResult> SendAsync(
        HttpMethod method, Uri url, IReadOnlyCollection<string> allowedHosts, IReadOnlyDictionary<string, string> headers, byte[]? jsonBody,
        CancellationToken cancellationToken)
    {
        if (!allowedHosts.Contains(url.IdnHost, StringComparer.OrdinalIgnoreCase))
        {
            throw new FetchException("host_not_allowed", url.IdnHost);
        }

        Requested.Enqueue($"{method} {url.AbsoluteUri}");
        var (status, body) = Api?.Invoke(method, url, headers, jsonBody is null ? null : Encoding.UTF8.GetString(jsonBody)) ?? (HttpStatusCode.NotFound, "");
        return Task.FromResult(new FetchResult(url, status, "application/json", Encoding.UTF8.GetBytes(body)));
    }

    public void Clear()
    {
        _pages.Clear();
        _rendered.Clear();
        _renderFailures.Clear();
        OnGet = null;
    }

    public Task<FetchResult> RenderAsync(Uri url, IReadOnlyCollection<string> allowedHosts, CancellationToken cancellationToken)
    {
        if (!CanRender)
        {
            throw new FetchException("render_unavailable", "No browser.");
        }

        if (!allowedHosts.Contains(url.IdnHost, StringComparer.OrdinalIgnoreCase))
        {
            throw new FetchException("host_not_allowed", url.IdnHost);
        }

        Requested.Enqueue("render:" + url.AbsoluteUri);
        if (_renderFailures.TryGetValue(url.AbsoluteUri, out var code))
        {
            throw new FetchException(code, "The page couldn't be rendered.");
        }

        return Task.FromResult(_rendered.TryGetValue(url.AbsoluteUri, out var body)
            ? new FetchResult(url, HttpStatusCode.OK, "text/html", Encoding.UTF8.GetBytes(body))
            : new FetchResult(url, HttpStatusCode.NotFound, "text/html", []));
    }

    public Task<FetchResult> GetAsync(Uri url, IReadOnlyCollection<string> allowedHosts, CancellationToken cancellationToken)
    {
        if (!allowedHosts.Contains(url.IdnHost, StringComparer.OrdinalIgnoreCase))
        {
            throw new FetchException("host_not_allowed", url.IdnHost);
        }

        Requested.Enqueue(url.AbsoluteUri);
        OnGet?.Invoke(url);
        var (status, body) = _pages.TryGetValue(url.AbsoluteUri, out var page) ? page : (HttpStatusCode.NotFound, "");
        return Task.FromResult(new FetchResult(url, status, "text/html", Encoding.UTF8.GetBytes(body)));
    }
}
