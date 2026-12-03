namespace BaytReel.Core.Sources;

/// <summary>
/// Opens a page in a headless browser and returns its HTML after the page's scripts have run, for
/// websites that only show their listings with JavaScript (architecture §4.5). The worker provides
/// the browser; elsewhere <see cref="NoPageRenderer"/> says it isn't available. Implementations
/// load the page itself only from the source's allowed hosts, and every request the page makes
/// through <see cref="SafeFetcher"/>'s limits.
/// </summary>
public interface IPageRenderer
{
    bool IsAvailable { get; }

    /// <exception cref="FetchException">Refused or failed; HTTP error statuses of the page are returned, not thrown.</exception>
    Task<FetchResult> RenderAsync(Uri url, IReadOnlyCollection<string> allowedHosts, CancellationToken cancellationToken);
}

/// <summary>Hosts without a browser (the API) can't render pages.</summary>
public sealed class NoPageRenderer : IPageRenderer
{
    public bool IsAvailable => false;

    public Task<FetchResult> RenderAsync(Uri url, IReadOnlyCollection<string> allowedHosts, CancellationToken cancellationToken) =>
        throw new FetchException("render_unavailable", "This host has no browser to render pages with.");
}
