using System.Text.Json;
using BaytReel.Core.Checks;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Agencies;
using BaytReel.Core.Listings;
using BaytReel.Core.Sources;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Fix.Tests;

public static class FixSeed
{
    /// <summary>A listing with a title finding (with a suggestion) and an outdated one (verify, no suggestion, no field).</summary>
    public static async Task<(Guid Listing, Guid Title, Guid Outdated)> SeedFixAsync(this BaytReelApiFactory factory, Guid agencyId, string reference = "CD1001")
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var source = new ListingSource { Id = Guid.NewGuid(), Kind = ListingSourceKind.Website, Name = "Website " + reference, CreatedAt = DateTimeOffset.UtcNow };
        db.ListingSources.Add(source);
        await db.SaveChangesAsync();
        var content = new ListingContent
        {
            Ref = reference,
            DealType = "sale",
            Category = "Apartment",
            Title = "APARTMENT/SALE/ACHRAFIEH",
            PriceAmount = 250_000,
            PriceCurrency = "usd",
            PricePeriod = PricePeriod.Total,
            Location = "Achrafieh",
            Attributes = new() { ["size_sqm"] = JsonSerializer.SerializeToElement(180) },
            PhotoUrls = [$"https://agency.example/p/{reference}/1.jpg"],
        };
        var listing = (await scope.ServiceProvider.GetRequiredService<ListingStore>()
            .UpsertFromSourceAsync(source, new SourceItem(reference, $"https://agency.example/p/{reference}", null, content), default)).ListingId;
        var title = new Finding
        {
            Id = Guid.NewGuid(), ListingId = listing, CheckCode = "title_format", Kind = FindingKind.Confirmed, Severity = FindingSeverity.Polish,
            Field = "title", CurrentValue = content.Title, SuggestedValue = "Apartment for sale in Achrafieh", Fingerprint = "t" + reference,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        var outdated = new Finding
        {
            Id = Guid.NewGuid(), ListingId = listing, CheckCode = "possibly_outdated", Kind = FindingKind.Verify, Severity = FindingSeverity.Serious,
            Fingerprint = "o" + reference, CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Findings.AddRange(title, outdated);
        await db.SaveChangesAsync();
        return (listing, title.Id, outdated.Id);
    }

    /// <summary>Lists agents (by code) on the agency's profile, so REFs starting with a code belong to that agent.</summary>
    public static async Task SetAgentCodesAsync(this BaytReelApiFactory factory, Guid agencyId, params string[] codes)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var profile = await db.AgencyProfiles.SingleOrDefaultAsync();
        if (profile is null)
        {
            profile = new AgencyProfile { AgencyId = agencyId };
            db.AgencyProfiles.Add(profile);
        }

        profile.SetAgents(codes.Select(c => new AgentContact(c, null, "+96170000000")));
        await db.SaveChangesAsync();
    }
}
