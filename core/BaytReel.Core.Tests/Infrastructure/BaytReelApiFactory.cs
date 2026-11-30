using BaytReel.Core.Features.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace BaytReel.Core.Tests.Infrastructure;

/// <summary>The API wired to the test database, a controllable clock and a capturing OTP sender.</summary>
public sealed class BaytReelApiFactory(ApiFixture fixture, (string Key, string Value)[] settings) : WebApplicationFactory<Program>
{
    /// <summary>Signs in as a platform admin (listed in Admin:PhoneNumbers).</summary>
    public const string AdminPhone = "+96170999000";

    public ApiFixture Fixture => fixture;

    public FakeTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);

    public CapturingOtpSender OtpSender { get; } = new();

    private Task<HttpClient>? _admin;

    /// <summary>One signed-in admin client per factory (a phone can only get a new code once a minute).</summary>
    public Task<HttpClient> AdminClientAsync() => _admin ??= this.CreateSignedInClientAsync(AdminPhone);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Default", fixture.AppConnectionString);
        builder.UseSetting("ConnectionStrings:Platform", fixture.PlatformConnectionString);
        builder.UseSetting("ConnectionStrings:Migrations", fixture.OwnerConnectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Otp:IpPermitLimit", "10000");
        builder.UseSetting("RateLimits:PermitLimit", "100000");
        builder.UseSetting("Admin:PhoneNumbers:0", AdminPhone);
        foreach (var (key, value) in settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Time);
            services.RemoveAll<IOtpSender>();
            services.AddSingleton<IOtpSender>(OtpSender);
        });
    }
}
