using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Products;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Studio.Drafts;

namespace BaytReel.Studio.Tests;

[Collection(StudioCollection.Name)]
public sealed class DraftTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    [Fact]
    public async Task Drafts_AreEmptyForANewStudioAgency()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);

        var overview = await agency.Owner.GetFromJsonAsync<DraftsOverview>("/api/studio/drafts", JsonDefaults.Options);

        Assert.Empty(overview!.Items);
        Assert.Equal(new DraftCounts(0, 0, 0, 0), overview.Counts);
        Assert.Null(overview.InboxAddress);
    }

    [Fact]
    public async Task Drafts_AnswerNotFound_ForAnAgencyWithoutStudio()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);

        await (await agency.Owner.GetAsync("/api/studio/drafts")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }
}
