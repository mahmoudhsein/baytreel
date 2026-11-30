using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Features.Agencies;
using BaytReel.Core.Products;
using BaytReel.Core.Tests.Infrastructure;

namespace BaytReel.Core.Tests;

[Collection(ApiCollection.Name)]
public class AdminTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    [Fact]
    public async Task NonAdmin_GetsNotFound()
    {
        var client = await _factory.CreateSignedInClientAsync();

        await (await client.GetAsync("/api/admin/agencies")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await client.PostAsJsonAsync("/api/admin/agencies", new { name = "X", slug = "xyz", ownerPhoneNumber = TestPhones.Next() }))
            .AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task Admin_CreatesAgency_AndSeesItInTheList()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var admin = await _factory.AdminClientAsync();

        var list = await admin.GetFromJsonAsync<List<AdminAgencyResponse>>("/api/admin/agencies", JsonDefaults.Options);

        var row = Assert.Single(list!, a => a.Id == agency.Id);
        Assert.Equal(1, row.Members);
        Assert.Equal([Product.Fix], row.Products);
    }

    [Fact]
    public async Task CreateAgency_RejectsTakenSlug()
    {
        var agency = await _factory.CreateAgencyAsync();
        var admin = await _factory.AdminClientAsync();

        var response = await admin.PostAsJsonAsync("/api/admin/agencies", new { name = "Copy", slug = agency.Slug, ownerPhoneNumber = TestPhones.Next() });

        await response.AssertProblemAsync(HttpStatusCode.Conflict, AdminErrorCodes.SlugTaken);
    }

    [Fact]
    public async Task SetProduct_EnablesAndDisables()
    {
        var agency = await _factory.CreateAgencyAsync();
        var admin = await _factory.AdminClientAsync();

        (await admin.PutAsJsonAsync($"/api/admin/agencies/{agency.Id}/products/studio", new { enabled = true })).EnsureSuccessStatusCode();
        var on = await agency.Owner.GetFromJsonAsync<AgencyResponse>("/api/agency", JsonDefaults.Options);
        (await admin.PutAsJsonAsync($"/api/admin/agencies/{agency.Id}/products/studio", new { enabled = false })).EnsureSuccessStatusCode();
        var off = await agency.Owner.GetFromJsonAsync<AgencyResponse>("/api/agency", JsonDefaults.Options);

        Assert.Equal([Product.Studio], on!.Products);
        Assert.Empty(off!.Products);
    }
}
