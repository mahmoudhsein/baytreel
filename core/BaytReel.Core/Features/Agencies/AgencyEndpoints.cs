using System.Text.RegularExpressions;
using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Agencies;

public sealed record AgencyResponse(Guid Id, string Name, string Slug, MemberRole Role, IReadOnlyList<Product> Products)
{
    /// <summary>The names the agency gave itself in its profile, so the app shows the one in the reader's language.</summary>
    public string? DisplayNameEn { get; init; }

    public string? DisplayNameAr { get; init; }
}

public sealed record AgencyProfileDto(
    string? DisplayNameEn,
    string? DisplayNameAr,
    string? PrimaryColor,
    string? Website,
    IReadOnlyList<string>? OfficePhones,
    string? WhatsAppNumber,
    string? AddressLine,
    int? OutdatedAfterMonths = null,
    IReadOnlyList<AgentContact>? Agents = null,
    string? AlertPhone = null,
    bool AlertPhoneOptedOut = false)
{
    public static AgencyProfileDto From(AgencyProfile p) => new(
        p.DisplayNameEn, p.DisplayNameAr, p.PrimaryColor, p.Website,
        p.OfficePhones, p.WhatsAppNumber, p.AddressLine, p.OutdatedAfterMonths,
        p.Agents(), p.AlertPhone, p.AlertPhoneOptedOut);
}

/// <summary>The current agency (X-Agency-Id) and its profile.</summary>
public static partial class AgencyEndpoints
{
    public static IEndpointRouteBuilder MapAgencyEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/agency").WithTags("Agency");
        group.MapGet("", GetAgency).RequireAgency().WithName("GetAgency");
        group.MapGet("/profile", GetProfile).RequireAgency().WithName("GetAgencyProfile");
        group.MapPut("/profile", UpdateProfile).RequireAgency(MemberRole.Staff).WithName("UpdateAgencyProfile");
        return app;
    }

    private static async Task<Results<Ok<AgencyResponse>, ProblemHttpResult>> GetAgency(
        CoreDbContext db, ITenantContext tenant, TimeProvider time, CancellationToken cancellationToken)
    {
        // RLS shows the current agency's row only; the filter below is for clarity.
        var agency = await db.Agencies.AsNoTracking().SingleOrDefaultAsync(a => a.Id == tenant.AgencyId, cancellationToken);
        if (agency is null)
        {
            return Problems.NotFound();
        }

        var now = time.GetUtcNow();
        var products = (await db.AgencyProducts.AsNoTracking().ToListAsync(cancellationToken))
            .Where(p => p.IsActiveAt(now))
            .Select(p => p.Product)
            .Order()
            .ToList();
        var profile = await db.AgencyProfiles.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return TypedResults.Ok(new AgencyResponse(agency.Id, agency.Name, agency.Slug, tenant.Role!.Value, products)
        {
            DisplayNameEn = profile?.DisplayNameEn,
            DisplayNameAr = profile?.DisplayNameAr,
        });
    }

    private static async Task<Ok<AgencyProfileDto>> GetProfile(CoreDbContext db, CancellationToken cancellationToken)
    {
        var profile = await db.AgencyProfiles.AsNoTracking().SingleOrDefaultAsync(cancellationToken) ?? new AgencyProfile();
        return TypedResults.Ok(AgencyProfileDto.From(profile));
    }

    private static async Task<Results<Ok<AgencyProfileDto>, ValidationProblem>> UpdateProfile(
        AgencyProfileDto request,
        CoreDbContext db,
        AuditLog audit,
        IOptions<PhoneOptions> phoneOptions,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var region = phoneOptions.Value.DefaultRegion;

        string? Text(string field, string? value, int max)
        {
            var v = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (v?.Length > max) errors[field] = [ValidationCodes.TooLong];
            return v;
        }

        var profile = await db.AgencyProfiles.SingleOrDefaultAsync(cancellationToken);
        var before = profile is null ? null : AgencyProfileDto.From(profile);
        if (profile is null)
        {
            profile = new AgencyProfile();
            db.AgencyProfiles.Add(profile);
        }

        profile.DisplayNameEn = Text("displayNameEn", request.DisplayNameEn, 120);
        profile.DisplayNameAr = Text("displayNameAr", request.DisplayNameAr, 120);
        profile.AddressLine = Text("addressLine", request.AddressLine, 200);

        profile.PrimaryColor = Text("primaryColor", request.PrimaryColor, 7);
        if (profile.PrimaryColor is not null && !HexColor().IsMatch(profile.PrimaryColor))
        {
            errors["primaryColor"] = [ValidationCodes.Unsupported];
        }

        profile.Website = Text("website", request.Website, 200);
        if (profile.Website is not null
            && !(Uri.TryCreate(profile.Website, UriKind.Absolute, out var site) && site.Scheme is "https" or "http"))
        {
            errors["website"] = [ValidationCodes.Unsupported];
        }

        // The profile page no longer edits office phones (the WhatsApp number is the contact); left out: kept as it is.
        if (request.OfficePhones is not null)
        {
            var phones = new List<string>();
            foreach (var phone in request.OfficePhones)
            {
                if (PhoneNumberNormalizer.TryNormalize(phone, region, out var e164)) phones.Add(e164);
                else errors["officePhones"] = [ValidationCodes.InvalidPhone];
            }

            if (phones.Count > 5) errors["officePhones"] = [ValidationCodes.TooMany];
            profile.OfficePhones = phones.Distinct().ToList();
        }

        profile.WhatsAppNumber = null;
        if (!string.IsNullOrWhiteSpace(request.WhatsAppNumber))
        {
            if (PhoneNumberNormalizer.TryNormalize(request.WhatsAppNumber, region, out var wa)) profile.WhatsAppNumber = wa;
            else errors["whatsAppNumber"] = [ValidationCodes.InvalidPhone];
        }

        // Left out (an older client): kept as it is. 0 turns the check off.
        if (request.OutdatedAfterMonths is { } months)
        {
            if (months is < 0 or > AgencyProfile.MaxOutdatedAfterMonths)
            {
                errors["outdatedAfterMonths"] = [ValidationCodes.OutOfRange];
            }
            else
            {
                profile.OutdatedAfterMonths = months;
            }
        }

        // Agents never sign in: the agency lists their REF code and WhatsApp number (Assistant alerts them). Left out (an
        // older client): kept as they are. Whoever replied STOP stays opted out.
        if (request.Agents is not null)
        {
            var stored = profile.Agents();
            var agents = new List<AgentContact>();
            foreach (var agent in request.Agents)
            {
                var code = agent.Code?.Trim().ToUpperInvariant() ?? string.Empty;
                var name = string.IsNullOrWhiteSpace(agent.Name) ? null : agent.Name.Trim();
                if (code.Length is 0 or > 20 || name?.Length > 40 || agents.Count >= AgencyProfile.MaxAgents || agents.Any(a => a.Code == code))
                {
                    errors["agents"] = [ValidationCodes.NotAllowed];
                    break;
                }

                if (!PhoneNumberNormalizer.TryNormalize(agent.Phone, region, out var agentPhone))
                {
                    errors["agents"] = [ValidationCodes.InvalidPhone];
                    break;
                }

                agents.Add(new AgentContact(code, name, agentPhone, stored.Any(a => a.Phone == agentPhone && a.OptedOut)));
            }

            string? alertPhone = null;
            if (!string.IsNullOrWhiteSpace(request.AlertPhone))
            {
                if (PhoneNumberNormalizer.TryNormalize(request.AlertPhone, region, out var normalized)) alertPhone = normalized;
                else errors["alertPhone"] = [ValidationCodes.InvalidPhone];
            }

            profile.AlertPhoneOptedOut = alertPhone is not null && alertPhone == profile.AlertPhone && profile.AlertPhoneOptedOut;
            profile.AlertPhone = alertPhone;
            profile.SetAgents(agents);
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        profile.UpdatedAt = time.GetUtcNow();
        var after = AgencyProfileDto.From(profile);
        audit.Record(db, "agency.profile_updated", "agency_profile", null, before, after);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(after);
    }

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex HexColor();
}

/// <summary>Finds which agent a REF belongs to: the agent's code is the start of the REF (CD in CD143282).</summary>
public static class AgentRef
{
    /// <summary>
    /// The longest listed code the REF starts with, uppercase, when what follows it is a digit, a dash or nothing
    /// (so "CD" matches CD143282 and CD-1432 but not CDX1432); null when no code fits.
    /// </summary>
    public static string? CodeOf(string? reference, IEnumerable<string> codes)
    {
        var text = reference?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        string? best = null;
        foreach (var code in codes)
        {
            var candidate = code.Trim().ToUpperInvariant();
            if (candidate.Length > (best?.Length ?? 0) && text.StartsWith(candidate, StringComparison.Ordinal)
                && (text.Length == candidate.Length || char.IsDigit(text[candidate.Length]) || text[candidate.Length] == '-'))
            {
                best = candidate;
            }
        }

        return best;
    }
}
