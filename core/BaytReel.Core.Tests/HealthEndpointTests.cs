using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace BaytReel.Core.Tests;

public class HealthEndpointTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client = factory
        .WithWebHostBuilder(b => b.UseSetting("Database:MigrateOnStartup", "false").UseSetting("Storage:CreateBucketOnStartup", "false"))
        .CreateClient();

    [Fact]
    public async Task Health_ReturnsOk_WithoutTouchingDatabase()
    {
        var response = await _client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Info_ReturnsApiName()
    {
        var info = await _client.GetFromJsonAsync<InfoResponse>("/api/info");

        Assert.NotNull(info);
        Assert.Equal("BaytReel API", info.Name);
    }

    [Fact]
    public async Task UnknownApiPath_ReturnsProblemDetails()
    {
        var response = await _client.GetAsync("/api/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    private sealed record InfoResponse(string Name, string Environment);
}
