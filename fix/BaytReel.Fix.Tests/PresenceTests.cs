using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Products;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Fix.Assignments;
using BaytReel.Fix.Proposals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Fix.Tests;

[Collection(FixCollection.Name)]
public sealed class PresenceTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    [Fact]
    public async Task TheQueue_SaysWhoIsReviewing_NeverTheReader_AndForgetsThemAfterTwoMinutes()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var agent = await _factory.AddMemberAsync(agency, "Agent");
        var (listing, _, _) = await _factory.SeedFixAsync(agency.Id, "PR1001");

        Assert.Empty((await agent.GetFromJsonAsync<QueuePage>("/api/fix/queue", JsonDefaults.Options))!.Reviewing!);

        // The owner opens a listing; the agent sees them reviewing, never themselves.
        var others = await (await agency.Owner.PostAsync($"/api/fix/listings/{listing}/presence", null)).Content
            .ReadFromJsonAsync<List<TeamMember>>(JsonDefaults.Options);
        Assert.Empty(others!);
        var seenByAgent = await (await agent.PostAsync($"/api/fix/listings/{listing}/presence", null)).Content
            .ReadFromJsonAsync<List<TeamMember>>(JsonDefaults.Options);
        Assert.Equal(["Owner"], seenByAgent!.Select(r => r.Name));
        Assert.Equal(["Owner"], (await agent.GetFromJsonAsync<QueuePage>("/api/fix/queue", JsonDefaults.Options))!.Reviewing!.Select(r => r.Name));

        // Two minutes after their last heartbeat they have left. (The row is aged; the shared test clock stays put.)
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE fix.review_presence SET seen_at = seen_at - interval '121 seconds' WHERE agency_id = {agency.Id}");
        }

        Assert.Empty((await agent.GetFromJsonAsync<QueuePage>("/api/fix/queue", JsonDefaults.Options))!.Reviewing!);
    }

    [Fact]
    public async Task AnotherAgency_GetsNotFound_ForPresence()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (listing, _, _) = await _factory.SeedFixAsync(agency.Id, "PR2001");
        var other = await _factory.CreateAgencyAsync(Product.Fix);

        await (await other.Owner.PostAsync($"/api/fix/listings/{listing}/presence", null)).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }
}
