using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Agencies;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Tests;

[Collection(ApiCollection.Name)]
public class AgencyTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    [Fact]
    public async Task GetAgency_ReturnsAgencyRoleAndEnabledProducts()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);

        var body = await agency.Owner.GetFromJsonAsync<AgencyResponse>("/api/agency", JsonDefaults.Options);

        Assert.Equal(agency.Id, body!.Id);
        Assert.Equal(MemberRole.Owner, body.Role);
        Assert.Equal([Product.Fix], body.Products);
    }

    [Fact]
    public async Task GetAgency_WithoutAgencyHeader_AsksForOne()
    {
        var client = await _factory.CreateSignedInClientAsync();

        await (await client.GetAsync("/api/agency")).AssertProblemAsync(HttpStatusCode.BadRequest, ErrorCodes.AgencyRequired);
    }

    [Fact]
    public async Task AnotherAgency_AnswersNotFound()
    {
        var mine = await _factory.CreateAgencyAsync();
        var theirs = await _factory.CreateAgencyAsync();

        mine.Owner.ForAgency(theirs.Id);

        await (await mine.Owner.GetAsync("/api/agency")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await mine.Owner.GetAsync("/api/agency/profile")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await mine.Owner.GetAsync("/api/agency/members")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task UnknownAgency_AnswersNotFound()
    {
        var client = (await _factory.CreateSignedInClientAsync()).ForAgency(Guid.NewGuid());

        await (await client.GetAsync("/api/agency")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task UpdateProfile_SavesNormalizedValues_AndWritesAudit()
    {
        var agency = await _factory.CreateAgencyAsync();

        var response = await agency.Owner.PutAsJsonAsync("/api/agency/profile", new
        {
            displayNameEn = "Cedar Homes",
            displayNameAr = "منازل الأرز",
            primaryColor = "#13293a",
            website = "https://example.com",
            officePhones = new[] { "01 123 456" },
            whatsAppNumber = "71 123 456",
            refPattern = @"^(?<agent>[A-Z]{2})\d{4,6}$",
        });

        response.EnsureSuccessStatusCode();
        var profile = await agency.Owner.GetFromJsonAsync<AgencyProfileDto>("/api/agency/profile");
        Assert.Equal("منازل الأرز", profile!.DisplayNameAr);
        var agencyInfo = await agency.Owner.GetFromJsonAsync<AgencyResponse>("/api/agency", JsonDefaults.Options);
        Assert.Equal("منازل الأرز", agencyInfo!.DisplayNameAr);
        Assert.Equal(["+9611123456"], profile.OfficePhones);
        Assert.Equal("+96171123456", profile.WhatsAppNumber);
        // Not sent: the default stays.
        Assert.Equal(6, profile.OutdatedAfterMonths);

        (await agency.Owner.PutAsJsonAsync("/api/agency/profile", new { outdatedAfterMonths = 0 })).EnsureSuccessStatusCode();
        Assert.Equal(0, (await agency.Owner.GetFromJsonAsync<AgencyProfileDto>("/api/agency/profile"))!.OutdatedAfterMonths);

        using var scope = _factory.Services.CreateScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        Assert.True(await db.AuditLog.AnyAsync(a => a.AgencyId == agency.Id && a.Action == "agency.profile_updated"));
    }

    [Theory]
    [InlineData("primaryColor", "red", ValidationCodes.Unsupported)]
    [InlineData("website", "javascript:alert(1)", ValidationCodes.Unsupported)]
    [InlineData("whatsAppNumber", "123", ValidationCodes.InvalidPhone)]
    [InlineData("refPattern", "([A-Z]", ValidationCodes.Unsupported)]
    [InlineData("refPattern", "(?<owner>[A-Z]+)", ValidationCodes.Unsupported)]
    public async Task UpdateProfile_RejectsBadValues(string field, string value, string code)
    {
        var agency = await _factory.CreateAgencyAsync();

        var response = await agency.Owner.PutAsJsonAsync("/api/agency/profile", new Dictionary<string, string> { [field] = value });

        await response.AssertValidationErrorAsync(field, code);
    }

    [Fact]
    public async Task UpdateProfile_RejectsAnOutdatedAgeOutOfRange()
    {
        var agency = await _factory.CreateAgencyAsync();

        var response = await agency.Owner.PutAsJsonAsync("/api/agency/profile", new { outdatedAfterMonths = 61 });

        await response.AssertValidationErrorAsync("outdatedAfterMonths", ValidationCodes.OutOfRange);
    }

    [Fact]
    public async Task UpdateProfile_NeedsManagerRole()
    {
        var agency = await _factory.CreateAgencyAsync();
        var agent = await _factory.AddMemberAsync(agency, MemberRole.Agent);

        var response = await agent.PutAsJsonAsync("/api/agency/profile", new { displayNameEn = "X" });

        await response.AssertProblemAsync(HttpStatusCode.Forbidden, ErrorCodes.Forbidden);
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync("/api/agency/profile")).StatusCode);
    }
}
