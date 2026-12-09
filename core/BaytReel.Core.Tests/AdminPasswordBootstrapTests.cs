using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Features.Auth;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Tests;

[Collection(ApiCollection.Name)]
public sealed class AdminPasswordBootstrapTests(ApiFixture fixture)
{
    private const string Bootstrap = "first-admin-password";

    [Fact]
    public async Task An_admin_signs_in_with_the_bootstrap_password_and_it_never_replaces_a_password()
    {
        await using var factory = fixture.CreateFactory(("Admin:BootstrapPassword", Bootstrap));
        var bootstrap = factory.Services.GetRequiredService<AdminPasswordBootstrap>();
        await bootstrap.RunAsync(default);

        var client = factory.CreateClient();
        var response = await client.PasswordSignInAsync(factory.AdminEmail, Bootstrap);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var session = (await response.Content.ReadFromJsonAsync<VerifyOtpResponse>(JsonDefaults.Options))!;
        Assert.True(session.Me.IsPlatformAdmin);

        // A second run, or a changed setting, leaves the existing password alone.
        Assert.Equal(0, await bootstrap.RunAsync(default));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PasswordSignInAsync(factory.AdminEmail, "another-password-1")).StatusCode);
    }
}
