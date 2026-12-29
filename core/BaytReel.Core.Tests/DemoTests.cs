using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Auth;
using BaytReel.Core.Features.Demo;
using BaytReel.Core.Listings;
using BaytReel.Core.Sources;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Tests;

[Collection(ApiCollection.Name)]
public sealed class DemoTests(ApiFixture fixture) : IAsyncLifetime
{
    private const string Code = "482915";
    private readonly string _email = TestEmails.Next();
    private readonly string _slug = "demo-" + Guid.NewGuid().ToString("N")[..8];
    private BaytReelApiFactory _factory = null!;

    public Task InitializeAsync()
    {
        _factory = fixture.CreateFactory(
            ("Demo:Enabled", "true"),
            ("Demo:Email", _email),
            ("Demo:Code", Code),
            ("Demo:AgencySlug", _slug),
            ("Demo:PublicUrl", "https://demo.example/"));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private async Task<Guid> SeedAsync()
    {
        // The API's start seeds in the background too; whichever runs first creates the agency.
        await _factory.Services.GetRequiredService<DemoSeeder>().SeedAsync(default);
        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        return await db.Agencies.Where(a => a.Slug == _slug).Select(a => a.Id).SingleAsync();
    }

    private async Task<HttpClient> SignInAsync()
    {
        var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Accepted, (await client.RequestOtpAsync(_email)).StatusCode);
        var response = await client.VerifyOtpAsync(_email, Code);
        response.EnsureSuccessStatusCode();
        var signIn = (await response.Content.ReadFromJsonAsync<VerifyOtpResponse>(JsonDefaults.Options))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", signIn.AccessToken);
        return client;
    }

    [Fact]
    public async Task DemoEmail_SignsInWithTheFixedCode_WithoutAnyMessage_AndIsNoAdmin()
    {
        var agencyId = await SeedAsync();

        // Requests never wait for a cooldown, and nothing is sent.
        var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Accepted, (await client.RequestOtpAsync(_email)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await client.RequestOtpAsync(_email)).StatusCode);
        Assert.Throws<InvalidOperationException>(() => _factory.OtpSender.LastCodeFor(_email));
        await (await client.VerifyOtpAsync(_email, "000000")).AssertProblemAsync(HttpStatusCode.BadRequest, AuthErrorCodes.OtpInvalid);

        // The code works again and again (several reviewers can sign in).
        await SignInAsync();
        var demo = await SignInAsync();
        var me = (await demo.GetFromJsonAsync<MeResponse>("/api/me", JsonDefaults.Options))!;
        Assert.False(me.IsPlatformAdmin);
        var agency = Assert.Single(me.Agencies);
        Assert.Equal(agencyId, agency.Id);
        Assert.Equal(MemberRole.Staff, agency.Role);
        Assert.Equal(HttpStatusCode.NotFound, (await demo.GetAsync("/api/admin/agencies")).StatusCode);

        // Any other agency stays out of reach.
        var other = await _factory.CreateAgencyAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await demo.ForAgency(other.Id).GetAsync("/api/listings")).StatusCode);
    }

    [Fact]
    public async Task TheDemoSignsInWithItsCodeAsThePassword_AndAdminsStillGetARealCode()
    {
        var demo = await (await _factory.CreateClient().PasswordSignInAsync(_email, Code)).Content.ReadFromJsonAsync<VerifyOtpResponse>(JsonDefaults.Options);
        Assert.False(demo!.Me.IsPlatformAdmin);
        await (await _factory.CreateClient().PasswordSignInAsync(_email, "135791")).AssertProblemAsync(HttpStatusCode.BadRequest, PasswordErrorCodes.InvalidCredentials);

        var email = _factory.AdminEmail;
        var client = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Accepted, (await client.RequestOtpAsync(email)).StatusCode);
        await (await client.VerifyOtpAsync(email, Code)).AssertProblemAsync(HttpStatusCode.BadRequest, AuthErrorCodes.OtpInvalid);
        Assert.Equal(HttpStatusCode.OK, (await client.VerifyOtpAsync(email, _factory.OtpSender.LastCodeFor(email))).StatusCode);
    }

    [Fact]
    public async Task Seeder_CreatesTheDemoAgencyOnce_AndItsListingsSyncAndGetFindings()
    {
        var agencyId = await SeedAsync();
        Assert.Null(await _factory.Services.GetRequiredService<DemoSeeder>().SeedAsync(default));

        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var source = await db.ListingSources.AsNoTracking().SingleAsync();
        Assert.Equal(ListingSourceKind.File, source.Kind);
        Assert.True(await db.Jobs.AnyAsync(j => j.Type == SyncRunner.JobType));

        var run = await scope.ServiceProvider.GetRequiredService<SyncRunner>().RunAsync(source, null, default);
        Assert.Empty(run.IncompleteReasons);
        Assert.Equal(43, await db.Listings.CountAsync(l => l.Status == ListingStatus.Active));
        var photo = await db.Listings.Where(l => l.Ref == "CS1001").SelectMany(l => l.Photos).OrderBy(p => p.Position).Select(p => p.SourceUrl).FirstAsync();
        Assert.Equal("https://demo.example/demo-photos/facade-cs1001.svg", photo);

        await scope.ServiceProvider.GetRequiredService<CheckRunner>().RunAsync(default);
        var codes = await db.Findings.Select(f => f.CheckCode).Distinct().ToListAsync();
        foreach (var expected in new[] { "deal_type_price", "price_outlier", "missing_field", "title_format", "ref_mismatch", "duplicate_ref", "possibly_outdated" })
        {
            Assert.Contains(expected, codes);
        }
        // The five demo listings with a common cover belong to the same development.
        // Reusing a project cover is intentional; filenames alone cannot establish a bad cover.
        Assert.DoesNotContain("shared_cover_photo", codes);
    }

    [Fact]
    public async Task Seeder_LeavesAnAgencyThatTookTheSlugAlone()
    {
        var factory = fixture.CreateFactory(
            ("Demo:Enabled", "true"), ("Demo:Email", TestEmails.Next()), ("Demo:Code", Code), ("Demo:AgencySlug", "unused-" + _slug));
        await using (factory)
        {
            var other = await factory.CreateAgencyAsync();
            var seeder = factory.Services.GetRequiredService<DemoSeeder>();
            var options = factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<DemoOptions>>().Value;
            options.AgencySlug = other.Slug;
            Assert.Null(await seeder.SeedAsync(default));

            await using var scope = factory.Services.CreateAsyncScope();
            await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
            Assert.Equal(1, await db.Memberships.CountAsync(m => m.AgencyId == other.Id));
            Assert.False(await db.ListingSources.AnyAsync(s => s.AgencyId == other.Id));
        }
    }

    [Fact]
    public async Task Seeder_GivesTheDemoAgencyItMadeEarlier_ToANewDemoEmail()
    {
        // The agency was made for the demo's earlier sign-in (its phone number, before sign-in moved to email).
        var agencyId = await SeedAsync();
        var newEmail = TestEmails.Next();
        var factory = fixture.CreateFactory(
            ("Demo:Enabled", "true"), ("Demo:Email", newEmail), ("Demo:Code", Code), ("Demo:AgencySlug", _slug));
        await using (factory)
        {
            Assert.Null(await factory.Services.GetRequiredService<DemoSeeder>().SeedAsync(default));
            Assert.Null(await factory.Services.GetRequiredService<DemoSeeder>().SeedAsync(default));

            var client = factory.CreateClient();
            var signIn = await client.VerifyOtpAsync(newEmail, Code);
            signIn.EnsureSuccessStatusCode();
            var me = (await signIn.Content.ReadFromJsonAsync<VerifyOtpResponse>(JsonDefaults.Options))!.Me;
            Assert.Equal(agencyId, Assert.Single(me.Agencies).Id);
            Assert.Equal(MemberRole.Staff, me.Agencies[0].Role);
        }
    }

    [Fact]
    public async Task DemoPhotos_AreServed_ByScene()
    {
        var client = _factory.CreateClient();
        var photo = await client.GetAsync("/demo-photos/villa-cs1041.svg");
        Assert.Equal(HttpStatusCode.OK, photo.StatusCode);
        Assert.Equal("image/svg+xml", photo.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/demo-photos/coming-soon.svg")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/demo-photos/castle-cs1.svg")).StatusCode);
    }

    [Fact]
    public void Validate_RefusesADemoEmailThatIsAnAdmin_OrABadCode()
    {
        static IConfiguration Config(params (string, string)[] values) =>
            new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Item1, v.Item2))).Build();

        DemoAccount.Validate(Config());
        DemoAccount.Validate(Config(("Demo:Enabled", "true"), ("Demo:Email", "Demo@Example.com"), ("Demo:Code", "123456")));
        Assert.Throws<InvalidOperationException>(() => DemoAccount.Validate(Config(
            ("Demo:Enabled", "true"), ("Demo:Email", "Demo@Example.com"), ("Demo:Code", "123456"), ("Admin:Emails:0", "demo@example.com"))));
        Assert.Throws<InvalidOperationException>(() => DemoAccount.Validate(Config(("Demo:Enabled", "true"), ("Demo:Email", "demo@example.com"), ("Demo:Code", "12345"))));
        Assert.Throws<InvalidOperationException>(() => DemoAccount.Validate(Config(("Demo:Enabled", "true"), ("Demo:Email", "nope"), ("Demo:Code", "123456"))));
    }
}

[Collection(ApiCollection.Name)]
public sealed class DemoOffTests(ApiFixture fixture)
{
    [Fact]
    public async Task WithoutTheDemo_NoPhotosAreServed()
    {
        var client = fixture.Factory.CreateClient();
        var response = await client.GetAsync("/demo-photos/villa-cs1041.svg");
        Assert.NotEqual("image/svg+xml", response.Content.Headers.ContentType?.MediaType);
    }
}
