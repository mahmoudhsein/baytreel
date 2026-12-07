using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Fix.Comments;

namespace BaytReel.Fix.Tests;

[Collection(FixCollection.Name)]
public sealed class CommentTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    [Fact]
    public async Task TheTeam_CommentsOnAListing_AndOnlyTheAuthorOrAManagerDeletes()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var agent = await _factory.AddMemberAsync(agency, MemberRole.Agent);
        var other = await _factory.AddMemberAsync(agency, MemberRole.Agent);
        var viewer = await _factory.AddMemberAsync(agency, MemberRole.Viewer);
        var (listing, _, _) = await _factory.SeedFixAsync(agency.Id, "CM1001");

        var added = await (await agent.PostAsJsonAsync($"/api/fix/listings/{listing}/comments", new { body = "  Owner confirmed it is for rent, I called him.  " }))
            .Content.ReadFromJsonAsync<CommentResponse>(JsonDefaults.Options);
        Assert.Equal(("Owner confirmed it is for rent, I called him.", true), (added!.Body, added.CanDelete));
        Assert.NotNull(added.AuthorName);

        await (await viewer.PostAsJsonAsync($"/api/fix/listings/{listing}/comments", new { body = "hi" })).AssertProblemAsync(HttpStatusCode.Forbidden, ErrorCodes.Forbidden);
        await (await agent.PostAsJsonAsync($"/api/fix/listings/{listing}/comments", new { body = " " })).AssertValidationErrorAsync("body", ValidationCodes.Required);
        await (await agent.PostAsJsonAsync($"/api/fix/listings/{listing}/comments", new { body = new string('a', CommentEndpoints.MaxLength + 1) }))
            .AssertValidationErrorAsync("body", ValidationCodes.TooLong);

        var seen = await viewer.GetFromJsonAsync<List<CommentResponse>>($"/api/fix/listings/{listing}/comments", JsonDefaults.Options);
        var comment = Assert.Single(seen!);
        Assert.False(comment.CanDelete);

        await (await other.DeleteAsync($"/api/fix/comments/{added.Id}")).AssertProblemAsync(HttpStatusCode.Forbidden, ErrorCodes.Forbidden);
        Assert.Equal(HttpStatusCode.NoContent, (await agency.Owner.DeleteAsync($"/api/fix/comments/{added.Id}")).StatusCode);
        Assert.Empty((await agent.GetFromJsonAsync<List<CommentResponse>>($"/api/fix/listings/{listing}/comments", JsonDefaults.Options))!);
    }

    [Fact]
    public async Task AnotherAgency_GetsNotFound_ForTheListingAndTheComment()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var other = await _factory.CreateAgencyAsync(Product.Fix);
        var (listing, _, _) = await _factory.SeedFixAsync(agency.Id, "CM2001");
        var added = await (await agency.Owner.PostAsJsonAsync($"/api/fix/listings/{listing}/comments", new { body = "Called the owner." }))
            .Content.ReadFromJsonAsync<CommentResponse>(JsonDefaults.Options);

        await (await other.Owner.GetAsync($"/api/fix/listings/{listing}/comments")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await other.Owner.PostAsJsonAsync($"/api/fix/listings/{listing}/comments", new { body = "x" })).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await other.Owner.DeleteAsync($"/api/fix/comments/{added!.Id}")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }
}
