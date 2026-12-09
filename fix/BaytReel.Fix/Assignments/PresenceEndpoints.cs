using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using BaytReel.Fix.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Fix.Assignments;

public sealed record TeamMember(Guid UserId, string? Name);

/// <summary>
/// Who has a listing open in the Fix review (architecture §5, step 4). Presence is a heartbeat the review page sends
/// while it is open; it is not audited and never touches the listing. (Listings are no longer assigned to a reviewer:
/// every user may review any listing.)
/// </summary>
public static class PresenceEndpoints
{
    /// <summary>How long after their last heartbeat someone still counts as reviewing.</summary>
    public static readonly TimeSpan PresenceWindow = TimeSpan.FromMinutes(2);

    public static IEndpointRouteBuilder MapPresenceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/fix").WithTags("Fix").RequireAgency().RequireProduct(Product.Fix);
        group.MapPost("/listings/{id:guid}/presence", Presence).WithName("FixReviewPresence");
        return app;
    }

/// <summary>The review page says the reader has this listing open; answers who else has.</summary>
    private static async Task<Results<Ok<List<TeamMember>>, ProblemHttpResult>> Presence(
        Guid id, CoreDbContext core, FixDbContext fix, ITenantContext tenant, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!await core.Listings.AnyAsync(l => l.Id == id, cancellationToken))
        {
            return Problems.NotFound();
        }

        var me = tenant.UserId!.Value;
        var now = time.GetUtcNow();
        var row = await fix.Presence.SingleOrDefaultAsync(p => p.UserId == me, cancellationToken);
        if (row is null)
        {
            fix.Presence.Add(new ReviewPresence { UserId = me, ListingId = id, SeenAt = now });
        }
        else
        {
            row.ListingId = id;
            row.SeenAt = now;
        }

        try
        {
            await fix.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Two tabs raced to add the first row; the other one's heartbeat says the same thing.
        }

        return TypedResults.Ok(await ReviewingAsync(core, fix, tenant, time, id, cancellationToken));
    }

    /// <summary>Others reviewing now: on one listing, or anywhere in the review when <paramref name="listingId"/> is null.</summary>
    internal static async Task<List<TeamMember>> ReviewingAsync(
        CoreDbContext core, FixDbContext fix, ITenantContext tenant, TimeProvider time, Guid? listingId, CancellationToken cancellationToken)
    {
        var since = time.GetUtcNow() - PresenceWindow;
        var me = tenant.UserId;
        var query = fix.Presence.AsNoTracking().Where(p => p.SeenAt >= since && p.UserId != me);
        if (listingId is { } l)
        {
            query = query.Where(p => p.ListingId == l);
        }

        var ids = await query.Select(p => p.UserId).ToListAsync(cancellationToken);
        return await MembersAsync(core, ids, cancellationToken);
    }

    /// <summary>Names of these users as members of the current agency, by name; people no longer members are left out.</summary>
    internal static async Task<List<TeamMember>> MembersAsync(CoreDbContext core, IEnumerable<Guid> userIds, CancellationToken cancellationToken)
    {
        var names = await Proposals.ProposalEndpoints.NamesAsync(core, userIds, cancellationToken);
        return names.Select(n => new TeamMember(n.Key, n.Value)).OrderBy(m => m.Name, StringComparer.CurrentCulture).ToList();
    }
}
