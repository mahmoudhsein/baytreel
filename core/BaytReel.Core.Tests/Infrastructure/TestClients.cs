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
/// <summary>An agency set up through the admin API, with the client of the first person who joined it with its code.</summary>
public sealed record TestAgency(Guid Id, string Slug, HttpClient Owner, string OwnerEmail, string Code);

public static class TestClients
{
    /// <summary>The password of every account the tests create.</summary>
    public const string Password = "correct horse battery";

    public static Task<HttpResponseMessage> RequestOtpAsync(this HttpClient client, string email, string language = "en") =>
        client.PostAsJsonAsync("/api/auth/otp/request", new { email, language });

    public static Task<HttpResponseMessage> VerifyOtpAsync(this HttpClient client, string email, string code) =>
        client.PostAsJsonAsync("/api/auth/otp/verify", new { email, code });

    /// <summary>An account for <paramref name="email"/> with <see cref="Password"/>, in no agency.</summary>
    public static async Task<string> CreateUserAsync(this BaytReelApiFactory factory, string? email = null)
    {
        email ??= TestEmails.Next();
        await using var scope = factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        var user = await UserDirectory.FindOrCreateAsync(db, email, TimeProvider.System, CancellationToken.None);
        user.PasswordHash = scope.ServiceProvider.GetRequiredService<PasswordHasher>().Hash(Password);
        await db.SaveChangesAsync();
        return email;
    }

    public static Task<HttpResponseMessage> PasswordSignInAsync(this HttpClient client, string email, string password = Password) =>
        client.PostAsJsonAsync("/api/auth/sign-in", new { email, password });

    public static Task<HttpResponseMessage> SignUpAsync(this HttpClient client, string agencyCode, string email, string name, string password = Password) =>
        client.PostAsJsonAsync("/api/auth/sign-up", new { agencyCode, email, password, name });

    /// <summary>Signs in: platform admins with the emailed code, everyone else with <see cref="Password"/>.</summary>
    public static async Task<VerifyOtpResponse> SignInAsync(this HttpClient client, BaytReelApiFactory factory, string email)
    {
        HttpResponseMessage response;
        if (email == factory.AdminEmail)
        {
            (await client.RequestOtpAsync(email)).EnsureSuccessStatusCode();
            response = await client.VerifyOtpAsync(email, factory.OtpSender.LastCodeFor(email));
        }
        else
        {
            response = await client.PasswordSignInAsync(email);
        }

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<VerifyOtpResponse>(JsonDefaults.Options))!;
    }

    /// <summary>Creates an account with the agency's code; returns a client signed in as that person, for the agency.</summary>
    public static async Task<(HttpClient Client, string Email)> JoinAsync(this BaytReelApiFactory factory, Guid agencyId, string code, string name)
    {
        var email = TestEmails.Next();
        var client = factory.CreateClient();
        var response = await client.SignUpAsync(code, email, name);
        response.EnsureSuccessStatusCode();
        var signUp = (await response.Content.ReadFromJsonAsync<VerifyOtpResponse>(JsonDefaults.Options))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", signUp.AccessToken);
        return (client.ForAgency(agencyId), email);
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
        var slug = "agency-" + Guid.NewGuid().ToString("N")[..10];
        var response = await admin.PostAsJsonAsync("/api/admin/agencies", new { name = "Agency " + slug, slug, products }, JsonDefaults.Options);
        response.EnsureSuccessStatusCode();
        var agency = (await response.Content.ReadFromJsonAsync<AdminAgencyResponse>(JsonDefaults.Options))!;
        var (owner, ownerEmail) = await factory.JoinAsync(agency.Id, agency.SignUpCode!, "Owner");
        return new TestAgency(agency.Id, slug, owner, ownerEmail, agency.SignUpCode!);
    }

    /// <summary>Someone else joins the agency with its code; returns their client for that agency.</summary>
    public static async Task<HttpClient> AddMemberAsync(this BaytReelApiFactory factory, TestAgency agency, string displayName = "Teammate") =>
        (await factory.JoinAsync(agency.Id, agency.Code, displayName)).Client;
}
