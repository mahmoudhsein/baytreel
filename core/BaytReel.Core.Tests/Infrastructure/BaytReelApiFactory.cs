using BaytReel.Core.Ai;
using BaytReel.Core.Speech;
using BaytReel.Core.Features.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace BaytReel.Core.Tests.Infrastructure;

/// <summary>The API wired to the test database, a controllable clock and a capturing OTP sender.</summary>
public sealed class BaytReelApiFactory(
    ApiFixture fixture,
    (string Key, string Value)[] settings,
    Action<IServiceCollection>? extraServices) : WebApplicationFactory<Program>
{
    /// <summary>A platform admin (listed in Admin:Emails); each factory has its own, since an address can only get a new code once a minute.</summary>
    public string AdminEmail { get; } = TestEmails.Next();

    /// <summary>The secret the tests sign Zernio webhook calls with (Assistant:Zernio:WebhookSecret).</summary>
    public const string ZernioWebhookSecret = "zernio-test-secret";

    public ApiFixture Fixture => fixture;

    public FakeTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);

    public CapturingOtpSender OtpSender { get; } = new();

    /// <summary>Answers model calls; never a real model in tests.</summary>
    public FakeAiProvider Ai { get; } = new();

    /// <summary>Answers voice-note transcriptions; never the real service in tests.</summary>
    public FakeSpeechTranscriber Speech { get; } = new();

    private Task<HttpClient>? _admin;

    /// <summary>One signed-in admin client per factory (an address can only get a new code once a minute).</summary>
    public Task<HttpClient> AdminClientAsync() => _admin ??= this.CreateSignedInClientAsync(AdminEmail);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Default", fixture.AppConnectionString);
        builder.UseSetting("ConnectionStrings:Platform", fixture.PlatformConnectionString);
        builder.UseSetting("ConnectionStrings:Migrations", fixture.OwnerConnectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Otp:IpPermitLimit", "10000");
        builder.UseSetting("Auth:Password:Iterations", "1000"); // fast hashes; production uses 600,000
        builder.UseSetting("RateLimits:PermitLimit", "100000");
        builder.UseSetting("Admin:Emails:0", AdminEmail);
        builder.UseSetting("Storage:ServiceUrl", fixture.StorageUrl);
        builder.UseSetting("Storage:Region", "us-east-1");
        builder.UseSetting("Assistant:Zernio:WebhookSecret", ZernioWebhookSecret);
        builder.UseSetting("Assistant:Zernio:WebBaseUrl", "https://app.example.test");
        builder.UseSetting("Storage:Bucket", ApiFixture.StorageBucket);
        builder.UseSetting("Storage:AccessKey", ApiFixture.StorageAccessKey);
        builder.UseSetting("Storage:SecretKey", ApiFixture.StorageSecretKey);
        builder.UseSetting("Storage:CreateBucketOnStartup", "true");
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
            services.RemoveAll<IAiProvider>();
            services.AddSingleton<IAiProvider>(Ai);
            services.RemoveAll<ISpeechTranscriber>();
            services.AddSingleton<ISpeechTranscriber>(Speech);
            extraServices?.Invoke(services);
        });
    }
}
