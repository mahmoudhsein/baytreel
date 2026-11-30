using System.Net;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Core.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Tests;

/// <summary>Product endpoints answer 404 for agencies without the product.</summary>
[Collection(ApiCollection.Name)]
public sealed class RequireProductTests(ApiFixture fixture)
{
    /// <summary>A tiny host with one Fix-only endpoint; the tenant comes from a header, as the tenancy middleware would set it.</summary>
    private async Task<WebApplication> StartProbeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["ConnectionStrings:Default"] = fixture.AppConnectionString;
        builder.Configuration["Storage:ServiceUrl"] = fixture.StorageUrl;
        builder.Configuration["Storage:Bucket"] = ApiFixture.StorageBucket;
        builder.Configuration["Storage:AccessKey"] = ApiFixture.StorageAccessKey;
        builder.Configuration["Storage:SecretKey"] = ApiFixture.StorageSecretKey;
        builder.Services.AddBaytReelCore(builder.Configuration);
        var app = builder.Build();
        app.Use(async (http, next) =>
        {
            if (Guid.TryParse(http.Request.Headers[TenantMiddleware.AgencyHeader], out var id))
            {
                http.RequestServices.GetRequiredService<TenantContext>().SetAgency(id, MemberRole.Owner);
            }

            await next(http);
        });
        app.MapGet("/probe/fix", () => Results.Ok()).RequireProduct(Product.Fix);
        await app.StartAsync();
        return app;
    }

    [Fact]
    public async Task EnabledProduct_Passes_OtherwiseNotFound()
    {
        var withFix = await fixture.Factory.CreateAgencyAsync(Product.Fix);
        var withoutFix = await fixture.Factory.CreateAgencyAsync(Product.Studio);
        await using var app = await StartProbeAsync();
        var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, (await client.ForAgency(withFix.Id).GetAsync("/probe/fix")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.ForAgency(withoutFix.Id).GetAsync("/probe/fix")).StatusCode);
        client.DefaultRequestHeaders.Remove(TenantMiddleware.AgencyHeader);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/probe/fix")).StatusCode);
    }
}
