using System.Net.Http.Headers;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Features.Auth;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;

namespace BaytReel.Core.Tests.Infrastructure;

/// <summary>An agency set up through the admin API, with its owner's signed-in client.</summary>
public sealed record TestAgency(Guid Id, string Slug, HttpClient Owner, string OwnerPhone);

public static class TestClients
{
    public static Task<HttpResponseMessage> RequestOtpAsync(this HttpClient client, string phoneNumber, string language = "en") =>
        client.PostAsJsonAsync("/api/auth/otp/request", new { phoneNumber, language });

    public static Task<HttpResponseMessage> VerifyOtpAsync(this HttpClient client, string phoneNumber, string code) =>
        client.PostAsJsonAsync("/api/auth/otp/verify", new { phoneNumber, code });

    /// <summary>Runs the full OTP flow and returns the verify response.</summary>
    public static async Task<VerifyOtpResponse> SignInAsync(this HttpClient client, BaytReelApiFactory factory, string phoneNumber)
    {
        (await client.RequestOtpAsync(phoneNumber)).EnsureSuccessStatusCode();
        var response = await client.VerifyOtpAsync(phoneNumber, factory.OtpSender.LastCodeFor(phoneNumber));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<VerifyOtpResponse>(JsonDefaults.Options))!;
    }

    /// <summary>A new client signed in as <paramref name="phoneNumber"/> (a fresh user by default).</summary>
    public static async Task<HttpClient> CreateSignedInClientAsync(this BaytReelApiFactory factory, string? phoneNumber = null)
    {
        var client = factory.CreateClient();
        var signIn = await client.SignInAsync(factory, phoneNumber ?? TestPhones.Next());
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
        var ownerPhone = TestPhones.Next();
        var slug = "agency-" + Guid.NewGuid().ToString("N")[..10];
        var response = await admin.PostAsJsonAsync("/api/admin/agencies",
            new { name = "Agency " + slug, slug, ownerPhoneNumber = ownerPhone, ownerName = "Owner", products }, JsonDefaults.Options);
        response.EnsureSuccessStatusCode();
        var agency = (await response.Content.ReadFromJsonAsync<AdminAgencyResponse>(JsonDefaults.Options))!;
        var owner = (await factory.CreateSignedInClientAsync(ownerPhone)).ForAgency(agency.Id);
        return new TestAgency(agency.Id, slug, owner, ownerPhone);
    }

    /// <summary>Adds a member with <paramref name="role"/> to the agency; returns their client for that agency.</summary>
    public static async Task<HttpClient> AddMemberAsync(this BaytReelApiFactory factory, TestAgency agency, MemberRole role)
    {
        var phone = TestPhones.Next();
        (await agency.Owner.PostAsJsonAsync("/api/agency/members", new { phoneNumber = phone, role, displayName = role.ToString() }, JsonDefaults.Options))
            .EnsureSuccessStatusCode();
        return (await factory.CreateSignedInClientAsync(phone)).ForAgency(agency.Id);
    }
}
