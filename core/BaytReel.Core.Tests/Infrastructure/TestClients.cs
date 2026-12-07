using System.Net.Http.Headers;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Features.Auth;
using BaytReel.Core.Features.Members;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Tests.Infrastructure;

/// <summary>An agency set up through the admin API, with its owner's signed-in client.</summary>
public sealed record TestAgency(Guid Id, string Slug, HttpClient Owner, string OwnerEmail);

public static class TestClients
{
    public static Task<HttpResponseMessage> RequestOtpAsync(this HttpClient client, string email, string language = "en") =>
        client.PostAsJsonAsync("/api/auth/otp/request", new { email, language });

    public static Task<HttpResponseMessage> VerifyOtpAsync(this HttpClient client, string email, string code) =>
        client.PostAsJsonAsync("/api/auth/otp/verify", new { email, code });

    /// <summary>
    /// An account for <paramref name="email"/>, as if an agency had added the person; only people with an account
    /// (or platform admins) can sign in.
    /// </summary>
    public static async Task<string> CreateUserAsync(this BaytReelApiFactory factory, string? email = null)
    {
        email ??= TestEmails.Next();
        await using var scope = factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        await UserDirectory.FindOrCreateAsync(db, email, TimeProvider.System, CancellationToken.None);
        return email;
    }

    /// <summary>Runs the full OTP flow and returns the verify response.</summary>
    public static async Task<VerifyOtpResponse> SignInAsync(this HttpClient client, BaytReelApiFactory factory, string email)
    {
        (await client.RequestOtpAsync(email)).EnsureSuccessStatusCode();
        var response = await client.VerifyOtpAsync(email, factory.OtpSender.LastCodeFor(email));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<VerifyOtpResponse>(JsonDefaults.Options))!;
    }

    /// <summary>A new client signed in as <paramref name="email"/>, who must have an account; by default a fresh user
    /// who belongs to no agency.</summary>
    public static async Task<HttpClient> CreateSignedInClientAsync(this BaytReelApiFactory factory, string? email = null)
    {
        var client = factory.CreateClient();
        var signIn = await client.SignInAsync(factory, email ?? await factory.CreateUserAsync());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", signIn.AccessToken);
        return client;
    }

    public static HttpClient ForAgency(this HttpClient client, Guid agencyId)
    {
        client.DefaultRequestHeaders.Remove(TenantMiddleware.AgencyHeader);
        client.DefaultRequestHeaders.Add(TenantMiddleware.AgencyHeader, agencyId.ToString());
        return client;
    }

    /// <summary>Creates an agency through the admin API; returns it with a client signed in as its owner.</summary>
    public static async Task<TestAgency> CreateAgencyAsync(this BaytReelApiFactory factory, params Product[] products)
    {
        var admin = await factory.AdminClientAsync();
        var ownerEmail = TestEmails.Next();
        var slug = "agency-" + Guid.NewGuid().ToString("N")[..10];
        var response = await admin.PostAsJsonAsync("/api/admin/agencies",
            new { name = "Agency " + slug, slug, ownerEmail, ownerName = "Owner", products }, JsonDefaults.Options);
        response.EnsureSuccessStatusCode();
        var agency = (await response.Content.ReadFromJsonAsync<AdminAgencyResponse>(JsonDefaults.Options))!;
        var owner = (await factory.CreateSignedInClientAsync(ownerEmail)).ForAgency(agency.Id);
        return new TestAgency(agency.Id, slug, owner, ownerEmail);
    }

    /// <summary>Adds a user to the agency (as the platform admin does); returns their client for that agency.</summary>
    public static async Task<HttpClient> AddMemberAsync(this BaytReelApiFactory factory, TestAgency agency, string displayName = "Teammate")
    {
        var email = TestEmails.Next();
        var admin = await factory.AdminClientAsync();
        (await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/users", new { email, displayName }, JsonDefaults.Options))
            .EnsureSuccessStatusCode();
        return (await factory.CreateSignedInClientAsync(email)).ForAgency(agency.Id);
    }
}
