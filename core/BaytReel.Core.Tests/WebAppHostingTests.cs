using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace BaytReel.Core.Tests;

/// <summary>The API serving the web app's production build from wwwroot.</summary>
public sealed class WebAppHostingTests : IDisposable
{
    private const string IndexHtml =
        "<!doctype html><html><head><title>BaytReel</title></head><body><div id=\"app\"></div>BUILT</body></html>";

    private readonly string _webRoot = Path.Combine(Path.GetTempPath(), "baytreel-webroot-" + Guid.NewGuid().ToString("N"));
    private readonly WebApplicationFactory<Program> _factory;

    public WebAppHostingTests()
    {
        Directory.CreateDirectory(Path.Combine(_webRoot, "assets"));
        File.WriteAllText(Path.Combine(_webRoot, "index.html"), IndexHtml);
        File.WriteAllText(Path.Combine(_webRoot, "assets", "index-abc123.js"), "console.log('" + new string('x', 2000) + "')");
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseSetting("webroot", _webRoot).UseSetting("Database:MigrateOnStartup", "false").UseSetting("Storage:CreateBucketOnStartup", "false"));
    }

    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_webRoot, recursive: true);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/fix/runs/3f2c9d7e-0000-0000-0000-000000000000")]
    public async Task AppScreens_AnswerWithIndexHtml_NotCached(string path)
    {
        var response = await _factory.CreateClient().GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("BUILT", await response.Content.ReadAsStringAsync());
        Assert.True(response.Headers.CacheControl?.NoCache);
    }

    [Fact]
    public async Task HashedAssets_AreCachedForever_AndCompressed()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/assets/index-abc123.js");
        request.Headers.AcceptEncoding.ParseAdd("br");

        var response = await _factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(TimeSpan.FromDays(365), response.Headers.CacheControl?.MaxAge);
        Assert.Contains("br", response.Content.Headers.ContentEncoding);
    }

    [Theory]
    [InlineData("/api/does-not-exist")]
    [InlineData("/assets/deleted-old-chunk.js")]
    public async Task UnknownApiPathsAndMissingFiles_Return404(string path)
    {
        var response = await _factory.CreateClient().GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("BUILT", await response.Content.ReadAsStringAsync());
    }
}
