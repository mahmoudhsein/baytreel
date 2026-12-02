using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Listings;
using BaytReel.Core.Products;
using BaytReel.Core.Sources;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Fix.Proposals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Fix.Tests;

[Collection(FixCollection.Name)]
public sealed class ProposalTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    /// <summary>A listing with a title finding (with a suggestion) and an outdated one (verify, no suggestion, no field).</summary>
    private async Task<(Guid Listing, Guid Title, Guid Outdated)> SeedAsync(Guid agencyId, string reference = "CD1001")
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var source = new ListingSource { Id = Guid.NewGuid(), Kind = ListingSourceKind.Website, Name = "Website " + reference, CreatedAt = DateTimeOffset.UtcNow };
        db.ListingSources.Add(source);
        await db.SaveChangesAsync();
        var content = new ListingContent
        {
            Ref = reference,
            DealType = "sale",
            Category = "Apartment",
            Title = "APARTMENT/SALE/ACHRAFIEH",
            PriceAmount = 250_000,
            PriceCurrency = "usd",
            PricePeriod = PricePeriod.Total,
            Location = "Achrafieh",
            Attributes = new() { ["size_sqm"] = JsonSerializer.SerializeToElement(180) },
        };
        var listing = (await scope.ServiceProvider.GetRequiredService<ListingStore>()
            .UpsertFromSourceAsync(source, new SourceItem(reference, null, null, content), default)).ListingId;
        var title = new Finding
        {
            Id = Guid.NewGuid(), ListingId = listing, CheckCode = "title_format", Kind = FindingKind.Confirmed, Severity = FindingSeverity.Polish,
            Field = "title", CurrentValue = content.Title, SuggestedValue = "Apartment for sale in Achrafieh", Fingerprint = "t" + reference,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        var outdated = new Finding
        {
            Id = Guid.NewGuid(), ListingId = listing, CheckCode = "possibly_outdated", Kind = FindingKind.Verify, Severity = FindingSeverity.Serious,
            Fingerprint = "o" + reference, CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Findings.AddRange(title, outdated);
        await db.SaveChangesAsync();
        return (listing, title.Id, outdated.Id);
    }

    private async Task<Finding> FindingAsync(Guid agencyId, Guid id)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        return await db.Findings.AsNoTracking().SingleAsync(f => f.AgencyId == agencyId && f.Id == id);
    }

    [Fact]
    public async Task Queue_ListsListingsWithOpenFindings_WorstFirst()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (first, _, _) = await SeedAsync(agency.Id, "CD2001");
        var (second, secondTitle, secondOutdated) = await SeedAsync(agency.Id, "CD2002");
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{secondOutdated}/decision", new { action = "reject" })).EnsureSuccessStatusCode();

        var queue = await agency.Owner.GetFromJsonAsync<QueuePage>("/api/fix/queue", JsonDefaults.Options);

        Assert.Equal(2, queue!.Total);
        Assert.Equal([first, second], queue.Items.Select(i => i.ListingId));
        Assert.Equal((2, 1, 1), (queue.Items[0].OpenFindings, queue.Items[0].Serious, queue.Items[0].Polish));
        var polish = await agency.Owner.GetFromJsonAsync<QueuePage>("/api/fix/queue?severity=serious", JsonDefaults.Options);
        Assert.Equal([first], polish!.Items.Select(i => i.ListingId));
        await (await agency.Owner.GetAsync("/api/fix/queue?kind=maybe")).AssertValidationErrorAsync("kind", ValidationCodes.Unsupported);
        Assert.NotEqual(Guid.Empty, secondTitle);
    }

    [Fact]
    public async Task Approve_Edit_Reject_AndUndo_RecordProposals_AndCloseTheFinding()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var agent = await _factory.AddMemberAsync(agency, MemberRole.Agent);
        var (listing, title, outdated) = await SeedAsync(agency.Id);

        var approved = await (await agent.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "approve" }))
            .Content.ReadFromJsonAsync<ProposalResponse>(JsonDefaults.Options);
        Assert.Equal((ProposalStatus.Approved, "title", "APARTMENT/SALE/ACHRAFIEH", "Apartment for sale in Achrafieh"),
            (approved!.Status, approved.Field, approved.OldValue, approved.NewValue));
        Assert.Equal("Agent", approved.DecidedByName);
        Assert.Equal(FindingStatus.Accepted, (await FindingAsync(agency.Id, title)).Status);

        // Changing one's mind before export: edit replaces the approval.
        var edited = await (await agent.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "edit", value = "  Sea-view apartment in Achrafieh " }))
            .Content.ReadFromJsonAsync<ProposalResponse>(JsonDefaults.Options);
        Assert.Equal((approved.Id, ProposalStatus.Edited, "Sea-view apartment in Achrafieh"), (edited!.Id, edited.Status, edited.NewValue));

        // A verify finding has no field to edit; rejecting it keeps the reason.
        await (await agent.PostAsJsonAsync($"/api/fix/findings/{outdated}/decision", new { action = "edit", value = "x" }))
            .AssertValidationErrorAsync("action", ValidationCodes.NotAllowed);
        var rejected = await (await agent.PostAsJsonAsync($"/api/fix/findings/{outdated}/decision", new { action = "reject", reason = "Still available, checked with the owner" }))
            .Content.ReadFromJsonAsync<ProposalResponse>(JsonDefaults.Options);
        Assert.Equal((ProposalStatus.Rejected, (string?)null, "Still available, checked with the owner"), (rejected!.Status, rejected.NewValue, rejected.Reason));
        Assert.Equal(FindingStatus.Rejected, (await FindingAsync(agency.Id, outdated)).Status);

        var proposals = await agent.GetFromJsonAsync<List<ProposalResponse>>($"/api/fix/listings/{listing}/proposals", JsonDefaults.Options);
        Assert.Equal(2, proposals!.Count);

        Assert.Equal(HttpStatusCode.NoContent, (await agent.DeleteAsync($"/api/fix/findings/{outdated}/decision")).StatusCode);
        Assert.Equal(FindingStatus.Open, (await FindingAsync(agency.Id, outdated)).Status);
        Assert.Single((await agent.GetFromJsonAsync<List<ProposalResponse>>($"/api/fix/listings/{listing}/proposals", JsonDefaults.Options))!);

        await (await agent.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "maybe" }))
            .AssertValidationErrorAsync("action", ValidationCodes.Unsupported);
        await (await agent.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "edit", value = " " }))
            .AssertValidationErrorAsync("value", ValidationCodes.Required);

        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        var actions = await db.AuditLog.Where(a => a.AgencyId == agency.Id && a.EntityType == "finding").Select(a => a.Action).ToListAsync();
        Assert.Equal(["fix.decision_undone", "fix.finding_approved", "fix.finding_edited", "fix.finding_rejected"], actions.Order());
    }

    [Fact]
    public async Task Viewers_AndSupportViews_OnlyRead()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (listing, title, _) = await SeedAsync(agency.Id);
        var viewer = await _factory.AddMemberAsync(agency, MemberRole.Viewer);

        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/fix/queue")).StatusCode);
        await (await viewer.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "approve" }))
            .AssertProblemAsync(HttpStatusCode.Forbidden, ErrorCodes.Forbidden);

        var admin = await _factory.AdminClientAsync();
        (await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/impersonation", new { reason = "Checking the review queue" })).EnsureSuccessStatusCode();
        // Admin endpoints ignore the agency header, so the shared admin client can carry it.
        var support = admin.ForAgency(agency.Id);
        Assert.Equal(HttpStatusCode.OK, (await support.GetAsync($"/api/fix/listings/{listing}/proposals")).StatusCode);
        await (await support.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "approve" }))
            .AssertProblemAsync(HttpStatusCode.Forbidden, BaytReel.Core.Features.Admin.ImpersonationAccess.ReadOnlyCode);
        Assert.Equal(FindingStatus.Open, (await FindingAsync(agency.Id, title)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/api/admin/impersonation")).StatusCode);
        admin.DefaultRequestHeaders.Remove(BaytReel.Core.Web.TenantMiddleware.AgencyHeader);
    }

    [Fact]
    public async Task AnotherAgency_GetsNotFound_AndWithoutFixEverythingIsNotFound()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var other = await _factory.CreateAgencyAsync(Product.Fix);
        var withoutFix = await _factory.CreateAgencyAsync();
        var (listing, title, _) = await SeedAsync(agency.Id);

        await (await other.Owner.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "approve" }))
            .AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await other.Owner.DeleteAsync($"/api/fix/findings/{title}/decision")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await other.Owner.GetAsync($"/api/fix/listings/{listing}/proposals")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        Assert.Equal(0, (await other.Owner.GetFromJsonAsync<QueuePage>("/api/fix/queue", JsonDefaults.Options))!.Total);

        await (await withoutFix.Owner.GetAsync("/api/fix/queue")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        Assert.Equal(FindingStatus.Open, (await FindingAsync(agency.Id, title)).Status);
    }

    [Fact]
    public async Task AResolvedFinding_CannotBeDecided()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (_, title, _) = await SeedAsync(agency.Id);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
            await db.Findings.Where(f => f.Id == title).ExecuteUpdateAsync(s => s.SetProperty(f => f.Status, FindingStatus.Resolved));
        }

        await (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "approve" }))
            .AssertProblemAsync(HttpStatusCode.Conflict, FixErrorCodes.FindingClosed);
    }

    [Fact]
    public async Task BulkApprove_TakesOneConfirmedCheck_OnlyTheCountSeen_AndCanBeUndone()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (listing, title, outdated) = await SeedAsync(agency.Id, "CD3001");
        var (_, otherTitle, _) = await SeedAsync(agency.Id, "CD3002");
        var (_, decidedTitle, _) = await SeedAsync(agency.Id, "CD3003");
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{decidedTitle}/decision", new { action = "reject" })).EnsureSuccessStatusCode();
        var agent = await _factory.AddMemberAsync(agency, MemberRole.Agent);

        await (await agent.PostAsJsonAsync("/api/fix/bulk-approve", new { code = "title_format", expectedCount = 2 }))
            .AssertProblemAsync(HttpStatusCode.Forbidden, ErrorCodes.Forbidden);
        await (await agency.Owner.PostAsJsonAsync("/api/fix/bulk-approve", new { code = "title_format", expectedCount = 3 }))
            .AssertProblemAsync(HttpStatusCode.Conflict, FixErrorCodes.CountChanged);
        // Verify findings are never bulk-approved.
        await (await agency.Owner.PostAsJsonAsync("/api/fix/bulk-approve", new { code = "possibly_outdated", expectedCount = 3 }))
            .AssertProblemAsync(HttpStatusCode.Conflict, FixErrorCodes.CountChanged);

        var bulk = await (await agency.Owner.PostAsJsonAsync("/api/fix/bulk-approve", new { code = "title_format", expectedCount = 2 }))
            .Content.ReadFromJsonAsync<BulkApproveResponse>(JsonDefaults.Options);
        Assert.Equal(2, bulk!.Approved);
        Assert.Equal(FindingStatus.Accepted, (await FindingAsync(agency.Id, title)).Status);
        Assert.Equal(FindingStatus.Accepted, (await FindingAsync(agency.Id, otherTitle)).Status);
        Assert.Equal(FindingStatus.Rejected, (await FindingAsync(agency.Id, decidedTitle)).Status);
        Assert.Equal(FindingStatus.Open, (await FindingAsync(agency.Id, outdated)).Status);
        var proposal = Assert.Single((await agency.Owner.GetFromJsonAsync<List<ProposalResponse>>($"/api/fix/listings/{listing}/proposals", JsonDefaults.Options))!);
        Assert.Equal("Apartment for sale in Achrafieh", proposal.NewValue);

        // One of them is then edited by hand: undoing the bulk approval leaves that one.
        (await agent.PostAsJsonAsync($"/api/fix/findings/{otherTitle}/decision", new { action = "edit", value = "Apartment in Achrafieh" })).EnsureSuccessStatusCode();
        var undone = await (await agency.Owner.DeleteAsync($"/api/fix/bulk/{bulk.BatchId}")).Content.ReadFromJsonAsync<BulkApproveResponse>(JsonDefaults.Options);
        Assert.Equal(1, undone!.Approved);
        Assert.Equal(FindingStatus.Open, (await FindingAsync(agency.Id, title)).Status);
        Assert.Equal(FindingStatus.Accepted, (await FindingAsync(agency.Id, otherTitle)).Status);

        var other = await _factory.CreateAgencyAsync(Product.Fix);
        await (await other.Owner.DeleteAsync($"/api/fix/bulk/{bulk.BatchId}")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }
}
