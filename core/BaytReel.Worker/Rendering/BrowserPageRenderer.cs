using System.Diagnostics;
using System.Text;
using BaytReel.Core.Sources;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace BaytReel.Worker.Rendering;

public sealed class RenderOptions
{
    public const string SectionName = "Render";

    /// <summary>Off: website syncs can't read sites that need JavaScript.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Chromium to use instead of Playwright's own download (for example a system install).</summary>
    public string? ExecutablePath { get; set; }

    /// <summary>How long one page may take to load and settle.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>Pages open at once across all syncs on this worker (memory: the staging worker has 1 GiB).</summary>
    public int MaxPages { get; set; } = 1;
}

/// <summary>
/// Renders pages in a headless Chromium (architecture §4.5). The browser makes no connection of its
/// own: every request the page makes is intercepted and fetched by <see cref="SafeFetcher"/>, so the
/// same address checks, size and time limits apply. The page itself must be on the source's allowed
/// hosts; its scripts and data calls may come from any public host (sites load listings from their
/// own API or CDN), with their headers passed on. Images, fonts, styles, media, frames and known
/// trackers are never fetched.
/// </summary>
public sealed class BrowserPageRenderer(SafeFetcher fetcher, IOptions<RenderOptions> options, IOptions<FetcherOptions> fetcherOptions, ILogger<BrowserPageRenderer> logger)
    : IPageRenderer, IAsyncDisposable
{
    private static readonly string[] Trackers =
    [
        "google-analytics.com", "googletagmanager.com", "doubleclick.net", "googlesyndication.com", "googleadservices.com",
        "facebook.net", "facebook.com", "hotjar.com", "clarity.ms", "tiktok.com", "snapchat.com", "linkedin.com",
    ];

    private const int MaxPostBytes = 16 * 1024;

    /// <summary>How long a page's links and requests must stay unchanged before it counts as drawn.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(2.5);

    /// <summary>The longest a page is waited for after the network first goes quiet.</summary>
    private static readonly TimeSpan SettleMax = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan SettlePoll = TimeSpan.FromMilliseconds(250);

    private readonly SemaphoreSlim _start = new(1, 1);
    private readonly SemaphoreSlim _pages = new(Math.Max(1, options.Value.MaxPages));
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public bool IsAvailable => options.Value.Enabled;

    public async Task<FetchResult> RenderAsync(Uri url, IReadOnlyCollection<string> allowedHosts, CancellationToken cancellationToken)
    {
        if (!allowedHosts.Contains(url.IdnHost, StringComparer.OrdinalIgnoreCase))
        {
            throw new FetchException("host_not_allowed", $"{url.IdnHost} isn't on the source's allow-list.");
        }

        var browser = await BrowserAsync(cancellationToken);
        await _pages.WaitAsync(cancellationToken);
        try
        {
            await using var context = await browser.NewContextAsync(new BrowserNewContextOptions
            {
                UserAgent = fetcherOptions.Value.UserAgent,
                ServiceWorkers = ServiceWorkerPolicy.Block,
                AcceptDownloads = false,
                Locale = "en-US",
            });
            var stats = new RenderStats();
            await context.RouteAsync("**/*", route => HandleAsync(route, allowedHosts, stats, cancellationToken));
            var started = Stopwatch.GetTimestamp();
            var page = await context.NewPageAsync();
            var timeout = (float)options.Value.Timeout.TotalMilliseconds;
            IResponse? response;
            try
            {
                response = await page.GotoAsync(url.AbsoluteUri, new PageGotoOptions { WaitUntil = WaitUntilState.Load, Timeout = timeout });
            }
            catch (TimeoutException)
            {
                logger.LogWarning("Rendering {Host}{Path} timed out after {Seconds:0} s ({Stats})",
                    url.IdnHost, url.AbsolutePath, options.Value.Timeout.TotalSeconds, stats);
                throw new FetchException("timeout", $"The page didn't settle within {options.Value.Timeout.TotalSeconds:0} s.");
            }
            catch (PlaywrightException ex)
            {
                logger.LogWarning(ex, "Rendering {Host}{Path} failed ({Stats})", url.IdnHost, url.AbsolutePath, stats);
                throw new FetchException("render_failed", "The page couldn't be opened in the browser.", ex);
            }

            try
            {
                // Listings usually arrive by a data call after the page loads; wait for those to finish.
                await page.WaitForLoadStateAsync(LoadState.NetworkIdle, new PageWaitForLoadStateOptions { Timeout = timeout });
            }
            catch (TimeoutException)
            {
                // A page that keeps polling never goes quiet; read what it shows by now.
            }

            await SettleAsync(page, stats, timeout, cancellationToken);

            var html = await page.ContentAsync();
            logger.LogInformation("Rendered {Host}{Path} in {Ms} ms: {Stats}",
                url.IdnHost, url.AbsolutePath, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, stats);
            var status = (System.Net.HttpStatusCode)(response?.Status ?? 200);
            return new FetchResult(new Uri(page.Url), status, "text/html", Encoding.UTF8.GetBytes(html));
        }
        finally
        {
            _pages.Release();
        }
    }

    /// <summary>
    /// Waits until the page is drawn: no request of its own in flight and the same number of links for
    /// <see cref="Quiet"/>. "Network idle" alone isn't enough: single-page apps often load their filters
    /// first and only then ask for the listings, and on a slow machine that gap passes for idle.
    /// A page with no links at all is waited for up to <see cref="SettleMax"/>.
    /// </summary>
    private static async Task SettleAsync(IPage page, RenderStats stats, float timeoutMs, CancellationToken cancellationToken)
    {
        var limit = TimeSpan.FromMilliseconds(Math.Min(timeoutMs, SettleMax.TotalMilliseconds));
        var started = Stopwatch.GetTimestamp();
        var stableSince = started;
        var lastCount = -1;
        var lastRequests = -1;
        while (Stopwatch.GetElapsedTime(started) < limit)
        {
            var count = await page.Locator("a[href]").CountAsync();
            var requests = stats.Started;
            if (count != lastCount || requests != lastRequests || stats.InFlight > 0)
            {
                (lastCount, lastRequests, stableSince) = (count, requests, Stopwatch.GetTimestamp());
            }
            else if (count > 0 && Stopwatch.GetElapsedTime(stableSince) >= Quiet)
            {
                return;
            }

            await Task.Delay(SettlePoll, cancellationToken);
        }
    }

    private async Task HandleAsync(IRoute route, IReadOnlyCollection<string> allowedHosts, RenderStats stats, CancellationToken cancellationToken)
    {
        var request = route.Request;
        try
        {
            if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var url) || url.Scheme is not ("https" or "http"))
            {
                await route.AbortAsync();
                return;
            }

            switch (request.ResourceType)
            {
                case "document" when request.IsNavigationRequest && request.Frame.ParentFrame is null:
                    // The page itself: only the agency's own hosts.
                    FetchResult page;
                    using (stats.Begin())
                    {
                        page = await fetcher.GetAsync(url, allowedHosts, cancellationToken);
                    }

                    stats.Served();
                    await route.FulfillAsync(new RouteFulfillOptions
                    {
                        Status = (int)page.Status,
                        ContentType = page.ContentType ?? "text/html",
                        BodyBytes = page.Body,
                    });
                    return;
                // Styles too: bundlers load a code chunk only once its stylesheet has loaded.
                case "script" or "xhr" or "fetch" or "stylesheet" when !IsTracker(url):
                    if (request.Method == "OPTIONS")
                    {
                        await route.FulfillAsync(new RouteFulfillOptions { Status = 204, Headers = Preflight(request) });
                        return;
                    }

                    // Data calls may POST their search filters; nothing else is sent, and never a large body.
                    var post = request.Method == "POST" && request.ResourceType is "xhr" or "fetch" && request.PostDataBuffer is not { Length: > MaxPostBytes };
                    if (request.Method != "GET" && !post)
                    {
                        await route.AbortAsync();
                        return;
                    }

                    FetchResult result;
                    using (stats.Begin())
                    {
                        result = await fetcher.SendForPageAsync(
                            post ? HttpMethod.Post : HttpMethod.Get, url, request.Headers, post ? request.PostDataBuffer ?? [] : null, cancellationToken);
                    }

                    stats.Served();
                    await route.FulfillAsync(new RouteFulfillOptions
                    {
                        Status = (int)result.Status,
                        Headers = (result.Headers ?? []).ToDictionary(h => h.Key, h => h.Value, StringComparer.OrdinalIgnoreCase),
                        BodyBytes = result.Body,
                    });
                    return;
                default:
                    // Images, fonts, styles, media, frames, beacons and trackers aren't needed to read listings.
                    await route.AbortAsync();
                    return;
            }
        }
        catch (FetchException ex)
        {
            logger.LogDebug("Rendered page request to {Host} refused: {Code}", SafeHost(request.Url), ex.Code);
            stats.Refused(request.ResourceType, ex.Code);
            await TryAbortAsync(route);
        }
        catch (OperationCanceledException)
        {
            await TryAbortAsync(route);
        }
    }

    /// <summary>What a rendered page asked for, for the log: a blank page with refused scripts says why it is blank.</summary>
    private sealed class RenderStats
    {
        private readonly Lock _lock = new();
        private readonly Dictionary<string, int> _refused = new(StringComparer.Ordinal);
        private int _served;
        private int _started;
        private int _inFlight;

        public int Started => Volatile.Read(ref _started);

        public int InFlight => Volatile.Read(ref _inFlight);

        /// <summary>A request is being fetched; disposing the result marks it done.</summary>
        public IDisposable Begin()
        {
            Interlocked.Increment(ref _started);
            Interlocked.Increment(ref _inFlight);
            return new Done(this);
        }

        public void Served() => Interlocked.Increment(ref _served);

        private sealed class Done(RenderStats stats) : IDisposable
        {
            private int _disposed;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    Interlocked.Decrement(ref stats._inFlight);
                }
            }
        }

        public void Refused(string resourceType, string code)
        {
            lock (_lock)
            {
                var key = $"{resourceType}:{code}";
                _refused[key] = _refused.GetValueOrDefault(key) + 1;
            }
        }

        public override string ToString()
        {
            lock (_lock)
            {
                return _refused.Count == 0
                    ? $"{_served} requests served"
                    : $"{_served} requests served, refused {string.Join(", ", _refused.Select(r => $"{r.Key} x{r.Value}"))}";
            }
        }
    }

    private static Dictionary<string, string> Preflight(IRequest request)
    {
        request.Headers.TryGetValue("origin", out var origin);
        request.Headers.TryGetValue("access-control-request-headers", out var headers);
        return new Dictionary<string, string>
        {
            ["Access-Control-Allow-Origin"] = origin ?? "*",
            ["Access-Control-Allow-Methods"] = "GET, POST",
            ["Access-Control-Allow-Headers"] = headers ?? "*",
        };
    }

    private static bool IsTracker(Uri url) =>
        Trackers.Any(t => url.IdnHost.Equals(t, StringComparison.OrdinalIgnoreCase) || url.IdnHost.EndsWith("." + t, StringComparison.OrdinalIgnoreCase));

    private static string SafeHost(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.IdnHost : "?";

    private static async Task TryAbortAsync(IRoute route)
    {
        try
        {
            await route.AbortAsync();
        }
        catch (PlaywrightException)
        {
            // The page is already closed.
        }
    }

    private async Task<IBrowser> BrowserAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            throw new FetchException("render_unavailable", "Rendering is turned off (Render:Enabled).");
        }

        if (_browser is { IsConnected: true })
        {
            return _browser;
        }

        await _start.WaitAsync(cancellationToken);
        try
        {
            if (_browser is { IsConnected: true })
            {
                return _browser;
            }

            _playwright ??= await Playwright.CreateAsync();
            _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = true,
                ExecutablePath = string.IsNullOrWhiteSpace(options.Value.ExecutablePath) ? null : options.Value.ExecutablePath,
            });
            logger.LogInformation("Headless browser started for rendering pages");
            return _browser;
        }
        catch (Exception ex) when (ex is PlaywrightException or System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            // Win32Exception: the driver itself couldn't start (for example not executable). The sync
            // then stops with render_unavailable instead of failing the job without a reason.
            logger.LogError(ex, "The headless browser couldn't be started");
            throw new FetchException("render_unavailable", "The headless browser couldn't be started.", ex);
        }
        finally
        {
            _start.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_browser is not null)
        {
            await _browser.CloseAsync();
        }

        _playwright?.Dispose();
        _start.Dispose();
        _pages.Dispose();
    }
}
