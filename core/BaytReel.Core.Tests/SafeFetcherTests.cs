using System.Net;
using BaytReel.Core.Sources;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Tests;

public sealed class SafeFetcherTests : IAsyncLifetime
{
    private WebApplication _server = null!;
    private int _port;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _server = builder.Build();
        _server.MapGet("/ok", () => "hello");
        _server.MapGet("/big", () => new string('x', 2_000));
        _server.MapGet("/to-ok", (HttpContext c) => Results.Redirect($"http://localhost:{c.Connection.LocalPort}/ok"));
        _server.MapGet("/to-metadata", () => Results.Redirect("http://169.254.169.254/latest/meta-data/"));
        _server.MapGet("/loop", () => Results.Redirect("/loop"));
        _server.MapPost("/search", async (HttpContext c) =>
        {
            using var reader = new StreamReader(c.Request.Body);
            c.Response.Headers["Access-Control-Allow-Origin"] = "https://agency.example";
            return $"{c.Request.ContentType}|{c.Request.Headers["apikey"]}|{c.Request.Headers.Cookie}|{c.Request.Headers.UserAgent}|{await reader.ReadToEndAsync()}";
        });
        await _server.StartAsync();
        _port = new Uri(_server.Urls.First()).Port;
    }

    public async Task DisposeAsync() => await _server.DisposeAsync();

    /// <summary>Lets the loopback test server through; everything else is checked as in production.</summary>
    private SafeFetcher Fetcher(int maxBytes = 1_000) => new(
        new FetcherOptions { MaxBytes = maxBytes, Timeout = TimeSpan.FromSeconds(10) },
        a => !IPAddress.IsLoopback(a) && SafeFetcher.IsBlockedAddress(a),
        anyPortForTests: true);

    private Uri Local(string path, string host = "localhost") => new($"http://{host}:{_port}{path}");

    [Fact]
    public async Task AllowedHost_IsFetched_AndRedirectsAreFollowed()
    {
        using var fetcher = Fetcher();
        var direct = await fetcher.GetAsync(Local("/ok"), ["localhost"], default);
        var redirected = await fetcher.GetAsync(Local("/to-ok"), ["localhost"], default);

        Assert.Equal("hello", direct.Text);
        Assert.Equal(("hello", "/ok"), (redirected.Text, redirected.Url.AbsolutePath));
    }

    [Fact]
    public async Task Refusals()
    {
        using var fetcher = Fetcher();

        Assert.Equal("host_not_allowed", (await Assert.ThrowsAsync<FetchException>(() => fetcher.GetAsync(Local("/ok"), ["agency.example"], default))).Code);
        Assert.Equal("host_not_allowed", (await Assert.ThrowsAsync<FetchException>(() => fetcher.GetAsync(Local("/to-metadata"), ["localhost"], default))).Code);
        Assert.Equal("too_many_redirects", (await Assert.ThrowsAsync<FetchException>(() => fetcher.GetAsync(Local("/loop"), ["localhost"], default))).Code);
        Assert.Equal("too_large", (await Assert.ThrowsAsync<FetchException>(() => fetcher.GetAsync(Local("/big"), ["localhost"], default))).Code);
        Assert.Equal("bad_url", (await Assert.ThrowsAsync<FetchException>(() => fetcher.GetAsync(new Uri("file:///etc/passwd"), ["localhost"], default))).Code);
    }

    [Fact]
    public async Task ARenderedPagesDataCall_GoesToAnyPublicHost_WithItsHeadersAndBody_ButNoCookies()
    {
        using var fetcher = Fetcher();
        var headers = new Dictionary<string, string>
        {
            ["content-type"] = "application/json", ["apikey"] = "site-key", ["cookie"] = "session=1", ["user-agent"] = "Chrome",
        };

        var result = await fetcher.SendForPageAsync(HttpMethod.Post, Local("/search", "127.0.0.1"), headers, "{\"page\":2}"u8.ToArray(), default);

        // Not on any allow-list, but public (here: the test server): the site's own API call goes through.
        Assert.Equal("application/json|site-key||BaytReelBot/1.0 (+https://baytreel.com/bot)|{\"page\":2}", result.Text);
        Assert.Contains(result.Headers!, h => h.Key == "Access-Control-Allow-Origin" && h.Value == "https://agency.example");
        using var production = new SafeFetcher(Options.Create(new FetcherOptions()));
        Assert.Equal("blocked_address", (await Assert.ThrowsAsync<FetchException>(() =>
            production.SendForPageAsync(HttpMethod.Get, new Uri("http://169.254.169.254/"), headers, null, default))).Code);
    }

    [Fact]
    public async Task ProductionFetcher_RefusesInternalAddresses_AndOtherPorts()
    {
        using var fetcher = new SafeFetcher(Options.Create(new FetcherOptions()));

        Assert.Equal("blocked_address", (await Assert.ThrowsAsync<FetchException>(() => fetcher.GetAsync(new Uri("http://localhost/"), ["localhost"], default))).Code);
        Assert.Equal("blocked_address", (await Assert.ThrowsAsync<FetchException>(() => fetcher.GetAsync(new Uri("http://169.254.169.254/"), ["169.254.169.254"], default))).Code);
        Assert.Equal("bad_url", (await Assert.ThrowsAsync<FetchException>(() => fetcher.GetAsync(Local("/ok"), ["localhost"], default))).Code);
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.20.0.1", true)]
    [InlineData("192.168.1.1", true)]
    [InlineData("169.254.169.254", true)]
    [InlineData("100.100.0.1", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("224.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("fd00::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("::ffff:10.0.0.1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("2606:4700:4700::1111", false)]
    public void InternalAddresses_AreBlocked(string address, bool blocked) =>
        Assert.Equal(blocked, SafeFetcher.IsBlockedAddress(IPAddress.Parse(address)));
}
