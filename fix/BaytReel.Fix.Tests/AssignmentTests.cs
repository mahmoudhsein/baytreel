using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Auth;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Fix.Assignments;
using BaytReel.Fix.Proposals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Fix.Tests;

[Collection(FixCollection.Name)]
public sealed class AssignmentTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private static async Task<Guid> UserIdAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<MeResponse>("/api/me", JsonDefaults.Options))!.Id;

    private static async Task<AssignmentResponse> AssignAsync(HttpClient client, Guid listing, Guid? userId)
    {
        var response = await client.PutAsJsonAsync($"/api/fix/listings/{listing}/assignment", new { userId });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AssignmentResponse>(JsonDefaults.Options))!;
    }

    [Fact]
    public async Task AgentsTakeFreeListings_ManagersAssignAnyone_AndEveryChangeIsAudited()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var agent = await _factory.AddMemberAsync(agency, MemberRole.Agent);
        var other = await _factory.AddMemberAsync(agency, MemberRole.Agent);
        var viewer = await _factory.AddMemberAsync(agency, MemberRole.Viewer);
        var (agentId, otherId, viewerId) = (await UserIdAsync(agent), await UserIdAsync(other), await UserIdAsync(viewer));
        var (listing, _, _) = await _factory.SeedFixAsync(agency.Id, "AS1001");
        var url = $"/api/fix/listings/{listing}/assignment";

        var free = await agent.GetFromJsonAsync<AssignmentResponse>(url, JsonDefaults.Options);
        Assert.Null(free!.AssignedToUserId);
        Assert.Equal([agentId], free.Candidates.Select(c => c.UserId)); // agents may only take it themselves
        var asManager = await agency.Owner.GetFromJsonAsync<AssignmentResponse>(url, JsonDefaults.Options);
        Assert.Contains(asManager!.Candidates, c => c.UserId == otherId);
        Assert.DoesNotContain(asManager.Candidates, c => c.UserId == viewerId);
        Assert.Empty((await viewer.GetFromJsonAsync<AssignmentResponse>(url, JsonDefaults.Options))!.Candidates);

        var taken = await AssignAsync(agent, listing, agentId);
        Assert.Equal((agentId, "Agent"), (taken.AssignedToUserId!.Value, taken.AssignedToName));
        // Someone else's listing: an agent can neither take it nor let it go; nobody gives work to someone else but a manager.
        await (await other.PutAsJsonAsync(url, new { userId = otherId })).AssertProblemAsync(HttpStatusCode.Forbidden, ErrorCodes.Forbidden);
        await (await other.PutAsJsonAsync(url, new { userId = (Guid?)null })).AssertProblemAsync(HttpStatusCode.Forbidden, ErrorCodes.Forbidden);
        await (await agent.PutAsJsonAsync(url, new { userId = otherId })).AssertProblemAsync(HttpStatusCode.Forbidden, ErrorCodes.Forbidden);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync(url, new { userId = viewerId })).StatusCode);
        await (await agency.Owner.PutAsJsonAsync(url, new { userId = viewerId })).AssertValidationErrorAsync("userId", ValidationCodes.NotAllowed);
        await (await agency.Owner.PutAsJsonAsync(url, new { userId = Guid.NewGuid() })).AssertValidationErrorAsync("userId", ValidationCodes.NotAllowed);

        var manager = await _factory.AddMemberAsync(agency, MemberRole.Manager);
        var (ownerId, managerId) = (await UserIdAsync(agency.Owner), await UserIdAsync(manager));
        Assert.Contains(asManager.Candidates, c => c.UserId == ownerId);
        Assert.Equal(ownerId, (await AssignAsync(agency.Owner, listing, ownerId)).AssignedToUserId);
        Assert.Equal(managerId, (await AssignAsync(manager, listing, managerId)).AssignedToUserId);

        var moved = await AssignAsync(agency.Owner, listing, otherId);
        Assert.Equal((otherId, "Owner"), (moved.AssignedToUserId!.Value, moved.AssignedByName));
        Assert.Null((await AssignAsync(other, listing, null)).AssignedToUserId);

        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        var actions = await db.AuditLog.Where(a => a.AgencyId == agency.Id && a.EntityType == "listing" && a.EntityId == listing.ToString())
            .Select(a => a.Action).ToListAsync();
        Assert.Equal(["fix.listing_assigned", "fix.listing_assigned", "fix.listing_assigned", "fix.listing_assigned", "fix.listing_unassigned"], actions.Order());
    }

    [Fact]
    public async Task TheQueue_ShowsWhoHasEachListing_FiltersToMine_AndSaysWhoIsReviewing()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var agent = await _factory.AddMemberAsync(agency, MemberRole.Agent);
        var agentId = await UserIdAsync(agent);
        var (mine, _, _) = await _factory.SeedFixAsync(agency.Id, "AS2001");
        var (free, _, _) = await _factory.SeedFixAsync(agency.Id, "AS2002");
        await AssignAsync(agency.Owner, mine, agentId);

        var all = await agent.GetFromJsonAsync<QueuePage>("/api/fix/queue", JsonDefaults.Options);
        var item = all!.Items.Single(i => i.ListingId == mine);
        Assert.Equal((agentId, "Agent"), (item.AssignedToUserId!.Value, item.AssignedToName));
        Assert.Empty(all.Reviewing!);
        var me = await agent.GetFromJsonAsync<QueuePage>("/api/fix/queue?assigned=me", JsonDefaults.Options);
        Assert.Equal([mine], me!.Items.Select(i => i.ListingId));
        var none = await agent.GetFromJsonAsync<QueuePage>("/api/fix/queue?assigned=none", JsonDefaults.Options);
        Assert.Equal([free], none!.Items.Select(i => i.ListingId));
        await (await agent.GetAsync("/api/fix/queue?assigned=them")).AssertValidationErrorAsync("assigned", ValidationCodes.Unsupported);

        // The owner opens a listing; the agent sees them reviewing it, in the queue and on that listing, never themselves.
        var others = await (await agency.Owner.PostAsync($"/api/fix/listings/{free}/presence", null)).Content
            .ReadFromJsonAsync<List<TeamMember>>(JsonDefaults.Options);
        Assert.Empty(others!);
        (await agent.PostAsync($"/api/fix/listings/{free}/presence", null)).EnsureSuccessStatusCode();
        Assert.Equal(["Owner"], (await agent.GetFromJsonAsync<QueuePage>("/api/fix/queue", JsonDefaults.Options))!.Reviewing!.Select(r => r.Name));
        Assert.Equal(["Owner"], (await agent.GetFromJsonAsync<AssignmentResponse>($"/api/fix/listings/{free}/assignment", JsonDefaults.Options))!
            .Reviewing.Select(r => r.Name));
        Assert.Empty((await agent.GetFromJsonAsync<AssignmentResponse>($"/api/fix/listings/{mine}/assignment", JsonDefaults.Options))!.Reviewing);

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
    public async Task AnotherAgency_GetsNotFound_ForTheAssignmentAndPresence()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (listing, _, _) = await _factory.SeedFixAsync(agency.Id, "AS3001");
        var other = await _factory.CreateAgencyAsync(Product.Fix);
        var otherOwner = await UserIdAsync(other.Owner);

        await (await other.Owner.GetAsync($"/api/fix/listings/{listing}/assignment")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await other.Owner.PutAsJsonAsync($"/api/fix/listings/{listing}/assignment", new { userId = otherOwner }))
            .AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await other.Owner.PostAsync($"/api/fix/listings/{listing}/presence", null)).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        // A member of another agency can't be given this agency's listing either.
        await (await agency.Owner.PutAsJsonAsync($"/api/fix/listings/{listing}/assignment", new { userId = otherOwner }))
            .AssertValidationErrorAsync("userId", ValidationCodes.NotAllowed);
    }
}
