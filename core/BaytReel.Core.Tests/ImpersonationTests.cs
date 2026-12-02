using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Features.Auth;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Tests;

[Collection(ApiCollection.Name)]
public class ImpersonationTests(ApiFixture fixture)
{
    private const string Reason = "Agency asked why a listing is flagged";

    private readonly ApiFixture _fixture = fixture;

    [Fact]
    public async Task Start_RequiresAReason()
    {
        var factory = _fixture.Factory;
        var agency = await factory.CreateAgencyAsync();
        var admin = await factory.AdminClientAsync();

        await (await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/impersonation", new { reason = "" }))
            .AssertValidationErrorAsync("reason", ValidationCodes.Required);
        await (await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/impersonation", new { reason = "check" }))
            .AssertValidationErrorAsync("reason", ValidationCodes.TooShort);
        await (await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/impersonation", new { reason = new string('x', 501) }))
            .AssertValidationErrorAsync("reason", ValidationCodes.TooLong);
        await (await admin.PostAsJsonAsync($"/api/admin/agencies/{Guid.NewGuid()}/impersonation", new { reason = Reason }))
            .AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task NonAdmin_CannotStart()
    {
        var factory = _fixture.Factory;
        var agency = await factory.CreateAgencyAsync();
        var other = await factory.CreateAgencyAsync();

        await (await other.Owner.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/impersonation", new { reason = Reason }))
            .AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task SupportView_IsReadOnly_Audited_AndEndsOnStop()
    {
        var factory = _fixture.CreateFactory();
        var agency = await factory.CreateAgencyAsync();
        var admin = await factory.AdminClientAsync();
        admin.ForAgency(agency.Id);

        // Without a support view the admin is a stranger to the agency.
        await (await admin.GetAsync("/api/listings")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);

        var start = await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/impersonation", new { reason = Reason });
        Assert.Equal(HttpStatusCode.Created, start.StatusCode);
        var view = await start.Content.ReadFromJsonAsync<ImpersonationResponse>(JsonDefaults.Options);

        var me = await admin.GetFromJsonAsync<MeResponse>("/api/me", JsonDefaults.Options);
        Assert.Equal(agency.Id, Assert.Single(me!.Impersonations).AgencyId);

        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/listings")).StatusCode);
        await (await admin.PostAsJsonAsync("/api/listings", new { title = "x" }))
            .AssertProblemAsync(HttpStatusCode.Forbidden, ImpersonationAccess.ReadOnlyCode);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
            var audits = await db.AuditLog.Where(a => a.AgencyId == agency.Id && a.EntityId == view!.Id.ToString()).ToListAsync();
            var started = Assert.Single(audits, a => a.Action == "admin.impersonation_started");
            Assert.Equal(Reason, started.Reason);
            Assert.True(started.ByPlatformAdmin);
            var request = Assert.Single(audits, a => a.Action == "admin.impersonation_request");
            Assert.Equal("/api/listings", request.After!.RootElement.GetProperty("path").GetString());
        }

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/api/admin/impersonation")).StatusCode);

        await (await admin.GetAsync("/api/listings")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        me = await admin.GetFromJsonAsync<MeResponse>("/api/me", JsonDefaults.Options);
        Assert.Empty(me!.Impersonations);
    }

    [Fact]
    public async Task SupportView_Expires()
    {
        var factory = _fixture.CreateFactory();
        var agency = await factory.CreateAgencyAsync();
        var admin = await factory.AdminClientAsync();
        (await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/impersonation", new { reason = Reason })).EnsureSuccessStatusCode();
        admin.ForAgency(agency.Id);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/listings")).StatusCode);

        factory.Time.Advance(TimeSpan.FromMinutes(61));

        await (await admin.GetAsync("/api/listings")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task SeveralAgencies_CanBeOpenAtOnce_AndEachEndsOnItsOwn()
    {
        var factory = _fixture.CreateFactory();
        var first = await factory.CreateAgencyAsync();
        var second = await factory.CreateAgencyAsync();
        var admin = await factory.AdminClientAsync();

        var a = (await (await admin.PostAsJsonAsync($"/api/admin/agencies/{first.Id}/impersonation", new { reason = Reason }))
            .Content.ReadFromJsonAsync<ImpersonationResponse>(JsonDefaults.Options))!;
        factory.Time.Advance(TimeSpan.FromSeconds(1));
        (await admin.PostAsJsonAsync($"/api/admin/agencies/{second.Id}/impersonation", new { reason = Reason })).EnsureSuccessStatusCode();
        // Opening the same agency again replaces its view rather than adding one.
        factory.Time.Advance(TimeSpan.FromSeconds(1));
        (await admin.PostAsJsonAsync($"/api/admin/agencies/{second.Id}/impersonation", new { reason = Reason })).EnsureSuccessStatusCode();

        var me = await admin.GetFromJsonAsync<MeResponse>("/api/me", JsonDefaults.Options);
        Assert.Equal([first.Id, second.Id], me!.Impersonations.Select(v => v.AgencyId));

        // Both views work, and both stay read-only.
        admin.ForAgency(first.Id);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/listings")).StatusCode);
        admin.ForAgency(second.Id);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/listings")).StatusCode);
        await (await admin.PostAsJsonAsync("/api/listings", new { title = "x" }))
            .AssertProblemAsync(HttpStatusCode.Forbidden, ImpersonationAccess.ReadOnlyCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/admin/impersonation/{a.Id}")).StatusCode);
        me = await admin.GetFromJsonAsync<MeResponse>("/api/me", JsonDefaults.Options);
        Assert.Equal(second.Id, Assert.Single(me!.Impersonations).AgencyId);
        admin.ForAgency(first.Id);
        await (await admin.GetAsync("/api/listings")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }
}
