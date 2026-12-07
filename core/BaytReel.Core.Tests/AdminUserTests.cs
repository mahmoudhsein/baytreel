using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Features.Auth;
using BaytReel.Core.Features.Members;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Tests;

/// <summary>Moving people who signed in by phone over to email sign-in (architecture §4.2).</summary>
[Collection(ApiCollection.Name)]
public class AdminUserTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private static int _nextPhone = Random.Shared.Next(100_000, 400_000);

    /// <summary>A member who was added by phone before sign-in moved to email, as the migration leaves them.</summary>
    private async Task<User> AddPhoneOnlyMemberAsync(TestAgency agency, MemberRole role)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        var user = new User
        {
            Id = Guid.CreateVersion7(),
            PhoneNumber = $"+96171{Interlocked.Increment(ref _nextPhone):D6}",
            Name = "Rami",
            CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Users.Add(user);
        db.Memberships.Add(new Membership
        {
            AgencyId = agency.Id, Id = Guid.CreateVersion7(), UserId = user.Id, Role = role, DisplayName = "Rami", CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
        return user;
    }

    [Fact]
    public async Task NonAdmin_GetsNotFound()
    {
        var agency = await _factory.CreateAgencyAsync();
        var legacy = await AddPhoneOnlyMemberAsync(agency, MemberRole.Staff);

        await (await agency.Owner.GetAsync("/api/admin/users/without-email")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await agency.Owner.PutAsJsonAsync($"/api/admin/users/{legacy.Id}/email", new { email = agency.OwnerEmail }))
            .AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task Admin_GivesAPhoneOnlyMemberAnEmail_AndTheyKeepTheirAgencyAndRole()
    {
        var agency = await _factory.CreateAgencyAsync();
        var legacy = await AddPhoneOnlyMemberAsync(agency, MemberRole.Staff);
        var admin = await _factory.AdminClientAsync();

        var waiting = await admin.GetFromJsonAsync<List<AdminUserWithoutEmailResponse>>("/api/admin/users/without-email", JsonDefaults.Options);
        var row = Assert.Single(waiting!, u => u.Id == legacy.Id);
        Assert.Equal(legacy.PhoneNumber, row.PhoneNumber);
        Assert.Equal(new AdminUserAgency(agency.Id, "Agency " + agency.Slug, MemberRole.Staff), Assert.Single(row.Agencies));

        var email = TestEmails.Next();
        var set = await admin.PutAsJsonAsync($"/api/admin/users/{legacy.Id}/email", new { email = " " + email.ToUpperInvariant() });
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        Assert.Equal(email, (await set.Content.ReadFromJsonAsync<AdminUserResponse>(JsonDefaults.Options))!.Email);

        // They also need a password (sign-in moved on to passwords): the admin gives a temporary one.
        var users = await admin.GetFromJsonAsync<AgencyUsersResponse>($"/api/admin/agencies/{agency.Id}/users", JsonDefaults.Options);
        var membership = users!.Users.Single(u => u.UserId == legacy.Id);
        var reset = await (await admin.PostAsync($"/api/admin/agencies/{agency.Id}/users/{membership.Id}/password", null)).Content
            .ReadFromJsonAsync<TemporaryPasswordResponse>(JsonDefaults.Options);
        var signIn = (await (await _factory.CreateClient().PasswordSignInAsync(email, reset!.TemporaryPassword)).Content
            .ReadFromJsonAsync<VerifyOtpResponse>(JsonDefaults.Options))!;
        Assert.Equal(legacy.Id, signIn.Me.Id);
        var mine = Assert.Single(signIn.Me.Agencies);
        Assert.Equal((agency.Id, MemberRole.Staff), (mine.Id, mine.Role));

        waiting = await admin.GetFromJsonAsync<List<AdminUserWithoutEmailResponse>>("/api/admin/users/without-email", JsonDefaults.Options);
        Assert.DoesNotContain(waiting!, u => u.Id == legacy.Id);

        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        var audit = await db.AuditLog.SingleAsync(a => a.Action == "admin.user_email_set" && a.EntityId == legacy.Id.ToString());
        Assert.Equal(agency.Id, audit.AgencyId);
        Assert.True(audit.ByPlatformAdmin);
    }

    [Fact]
    public async Task SetEmail_RefusesATakenEmail_AnAccountThatHasOne_AndABadAddress()
    {
        var agency = await _factory.CreateAgencyAsync();
        var legacy = await AddPhoneOnlyMemberAsync(agency, MemberRole.Staff);
        var admin = await _factory.AdminClientAsync();

        await (await admin.PutAsJsonAsync($"/api/admin/users/{legacy.Id}/email", new { email = agency.OwnerEmail }))
            .AssertProblemAsync(HttpStatusCode.Conflict, AdminUserErrorCodes.EmailTaken);
        await (await admin.PutAsJsonAsync($"/api/admin/users/{legacy.Id}/email", new { email = "71 557 121" }))
            .AssertValidationErrorAsync("email", ValidationCodes.InvalidEmail);

        (await admin.PutAsJsonAsync($"/api/admin/users/{legacy.Id}/email", new { email = TestEmails.Next() })).EnsureSuccessStatusCode();
        await (await admin.PutAsJsonAsync($"/api/admin/users/{legacy.Id}/email", new { email = TestEmails.Next() }))
            .AssertProblemAsync(HttpStatusCode.Conflict, AdminUserErrorCodes.EmailAlreadySet);
        await (await admin.PutAsJsonAsync($"/api/admin/users/{Guid.NewGuid()}/email", new { email = TestEmails.Next() }))
            .AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task PhoneOnlyMember_IsListedWithoutAnEmail_AndCannotSignIn()
    {
        var agency = await _factory.CreateAgencyAsync();
        var legacy = await AddPhoneOnlyMemberAsync(agency, MemberRole.Staff);

        var admin = await _factory.AdminClientAsync();
        var users = await admin.GetFromJsonAsync<AgencyUsersResponse>($"/api/admin/agencies/{agency.Id}/users", JsonDefaults.Options);
        Assert.Null(Assert.Single(users!.Users, m => m.UserId == legacy.Id).Email);

        var response = await _factory.CreateClient().RequestOtpAsync(legacy.PhoneNumber!);
        await response.AssertValidationErrorAsync("email", ValidationCodes.InvalidEmail);
    }
}
