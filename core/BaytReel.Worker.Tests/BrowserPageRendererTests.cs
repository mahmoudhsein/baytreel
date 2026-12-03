using System.Net;
using System.Net.Sockets;
using System.Text;
using AngleSharp.Html.Parser;
using BaytReel.Core.Sources;
using BaytReel.Worker.Rendering;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BaytReel.Worker.Tests;

/// <summary>
/// Renders pages from a local server in the real headless Chromium (install it once with
/// <c>pwsh core/BaytReel.Worker/bin/Debug/net10.0/playwright.ps1 install chromium</c>, or set
/// <c>BAYTREEL_CHROMIUM</c> to a Chromium binary).
/// </summary>
public sealed class BrowserPageRendererTests : IAsyncLifetime
{
    private readonly HttpListener _server = new();
    private readonly Dictionary<string, (string Type, string Body)> _routes = new(StringComparer.Ordinal);
    private Uri _base = null!;
    private BrowserPageRenderer _renderer = null!;
    private Task _serving = Task.CompletedTask;

    public Task InitializeAsync()
    {
        var port = FreePort();
        _base = new Uri($"http://127.0.0.1:{port}");
        _server.Prefixes.Add($"http://127.0.0.1:{port}/");
        _server.Start();
        _serving = Task.Run(ServeAsync);
        var fetcherOptions = new FetcherOptions { Timeout = TimeSpan.FromSeconds(10) };
        var fetcher = new SafeFetcher(fetcherOptions, _ => false, anyPortForTests: true);
        _renderer = new BrowserPageRenderer(
            fetcher,
            Options.Create(new RenderOptions { ExecutablePath = Environment.GetEnvironmentVariable("BAYTREEL_CHROMIUM"), Timeout = TimeSpan.FromSeconds(30) }),
            Options.Create(fetcherOptions),
            NullLogger<BrowserPageRenderer>.Instance);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _renderer.DisposeAsync();
        _server.Stop();
        await _serving.ContinueWith(_ => { });
    }

    /// <summary>
    /// The way a real agency site loads (and how the reader missed it on a slow server): the app asks
    /// for its filters, works for a while, and only then asks for the listings. The network is quiet in
    /// between, so "network idle" alone came too early and the page showed only its menu.
    /// </summary>
    [Fact]
    public async Task APageThatAsksForItsListingsLate_IsReadOnceTheyAreDrawn()
    {
        _routes["/"] = ("text/html", """
            <!doctype html><html><body>
            <nav><a href="/about">About</a><a href="/contact">Contact</a></nav>
            <div id="list"></div>
            <script>
              fetch('/api/filters').then(r => r.json()).then(() => new Promise(done => setTimeout(done, 1200)))
                .then(() => fetch('/api/listings')).then(r => r.json())
                .then(ids => { document.getElementById('list').innerHTML = ids.map(i => '<a href="/property/' + i + '">' + i + '</a>').join(''); });
            </script>
            </body></html>
            """);
        _routes["/api/filters"] = ("application/json", """{"types":["apartment"]}""");
        _routes["/api/listings"] = ("application/json", "[1,2,3,4,5]");

        var result = await _renderer.RenderAsync(new Uri(_base, "/"), [_base.IdnHost], CancellationToken.None);

        Assert.Equal(["/property/1", "/property/2", "/property/3", "/property/4", "/property/5"], Links(result.Text).Where(l => l.StartsWith("/property/", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task APageWithLinksFromTheStart_IsReadWithoutWaitingLong()
    {
        _routes["/"] = ("text/html", """<!doctype html><html><body><a href="/property/1">1</a><a href="/property/2">2</a></body></html>""");

        // The first render starts the browser, which on a busy machine takes seconds of its own.
        await _renderer.RenderAsync(new Uri(_base, "/"), [_base.IdnHost], CancellationToken.None);
        var started = DateTimeOffset.UtcNow;
        var result = await _renderer.RenderAsync(new Uri(_base, "/"), [_base.IdnHost], CancellationToken.None);

        Assert.Equal(["/property/1", "/property/2"], Links(result.Text));
        Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(10));
    }

    private static List<string> Links(string html) =>
        new HtmlParser().ParseDocument(html).QuerySelectorAll("a[href]").Select(a => a.GetAttribute("href")!).ToList();

    private async Task ServeAsync()
    {
        while (_server.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _server.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            var path = context.Request.Url!.AbsolutePath;
            var (type, body) = _routes.TryGetValue(path, out var route) ? route : ("text/plain", "not found");
            context.Response.StatusCode = route.Body is null ? 404 : 200;
            context.Response.ContentType = type;
            var bytes = Encoding.UTF8.GetBytes(body);
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
