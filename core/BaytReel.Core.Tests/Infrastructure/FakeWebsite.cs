using System.Collections.Concurrent;
using System.Net;
using System.Text;
using BaytReel.Core.Sources;

namespace BaytReel.Core.Tests.Infrastructure;

/// <summary>Serves pages from memory in place of <see cref="SafeFetcher"/>, with the same allow-list check.</summary>
public sealed class FakeWebsite : ISafeFetcher
{
    private readonly ConcurrentDictionary<string, (HttpStatusCode Status, string Body)> _pages = new();

    public ConcurrentQueue<string> Requested { get; } = new();

    public void Page(string url, string body, HttpStatusCode status = HttpStatusCode.OK) => _pages[url] = (status, body);

    public void Remove(string url) => _pages.TryRemove(url, out _);

    public void Clear() => _pages.Clear();

    public Task<FetchResult> GetAsync(Uri url, IReadOnlyCollection<string> allowedHosts, CancellationToken cancellationToken)
    {
        if (!allowedHosts.Contains(url.IdnHost, StringComparer.OrdinalIgnoreCase))
        {
            throw new FetchException("host_not_allowed", url.IdnHost);
        }

        Requested.Enqueue(url.AbsoluteUri);
        var (status, body) = _pages.TryGetValue(url.AbsoluteUri, out var page) ? page : (HttpStatusCode.NotFound, "");
        return Task.FromResult(new FetchResult(url, status, "text/html", Encoding.UTF8.GetBytes(body)));
    }
}
