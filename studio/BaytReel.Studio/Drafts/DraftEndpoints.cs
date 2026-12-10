using BaytReel.Core.Data;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BaytReel.Studio.Drafts;

/// <summary>Where agents forward listings: <c>Studio:InboxDomain</c> is the mail domain; unset until inbound email is set up.</summary>
public sealed class StudioInboxOptions
{
    public const string SectionName = "Studio";

    public string? InboxDomain { get; set; }
}

/// <summary>How many drafts wait in each state (all zero until drafts exist).</summary>
public sealed record DraftCounts(int ToReview, int Held, int Approved, int Exported);

/// <param name="InboxAddress">The address agents forward to; null while the agency has none yet.</param>
public sealed record DraftsOverview(string? InboxAddress, DraftCounts Counts, IReadOnlyList<DraftSummary> Items);

/// <summary>One draft in the inbox list.</summary>
public sealed record DraftSummary(Guid Id, string Title, string From, string Status, DateTimeOffset ReceivedAt);

/// <summary>Studio's first page: the inbox of new-listing drafts (architecture §6.1).</summary>
public static class DraftEndpoints
{
    public static IEndpointRouteBuilder MapDraftEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/studio/drafts").WithTags("Studio").RequireAgency().RequireProduct(Product.Studio);
        group.MapGet("", List).WithName("StudioDrafts");
        return app;
    }

    private static async Task<Ok<DraftsOverview>> List(
        CoreDbContext core, ITenantContext tenant, IOptions<StudioInboxOptions> options, CancellationToken cancellationToken)
    {
        var domain = options.Value.InboxDomain?.Trim();
        string? address = null;
        if (!string.IsNullOrEmpty(domain))
        {
            var slug = await core.Agencies.AsNoTracking()
                .Where(a => a.Id == tenant.AgencyId).Select(a => a.Slug).SingleOrDefaultAsync(cancellationToken);
            address = slug is null ? null : $"{slug}@{domain}";
        }

        return TypedResults.Ok(new DraftsOverview(address, new DraftCounts(0, 0, 0, 0), []));
    }
}
