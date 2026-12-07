using BaytReel.Core.Audit;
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

/// <summary>Assign the listing to this member, or to nobody when <c>UserId</c> is null.</summary>
public sealed record AssignRequest(Guid? UserId);

public sealed record TeamMember(Guid UserId, string? Name);

/// <param name="AssignedToUserId">Null when nobody has it.</param>
/// <param name="Reviewing">Other people who have this listing open now.</param>
/// <param name="Candidates">Who the reader may assign it to: every agent and up for managers, only themselves for agents,
/// nobody for viewers.</param>
public sealed record AssignmentResponse(
    Guid ListingId,
    Guid? AssignedToUserId,
    string? AssignedToName,
    string? AssignedByName,
    DateTimeOffset? AssignedAt,
    IReadOnlyList<TeamMember> Reviewing,
    IReadOnlyList<TeamMember> Candidates);

/// <summary>
/// Who reviews which listing (architecture §5, step 4). Managers assign anyone who may decide (agents and up); agents
/// take an unassigned listing or let go of their own. Changes are audited. Presence (who has a listing open) is a
/// heartbeat the review page sends while it is open; it is not audited and never touches the listing.
/// </summary>
public static class AssignmentEndpoints
{
    /// <summary>How long after their last heartbeat someone still counts as reviewing.</summary>
    public static readonly TimeSpan PresenceWindow = TimeSpan.FromMinutes(2);

    public static IEndpointRouteBuilder MapAssignmentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/fix").WithTags("Fix").RequireAgency().RequireProduct(Product.Fix);
        group.MapGet("/listings/{id:guid}/assignment", Get).WithName("FixListingAssignment");
        group.MapPut("/listings/{id:guid}/assignment", Assign).RequireAgency(MemberRole.Agent).WithName("FixAssignListing");
        group.MapPost("/listings/{id:guid}/presence", Presence).WithName("FixReviewPresence");
        return app;
    }

    private static async Task<Results<Ok<AssignmentResponse>, ProblemHttpResult>> Get(
        Guid id, CoreDbContext core, FixDbContext fix, ITenantContext tenant, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!await core.Listings.AnyAsync(l => l.Id == id, cancellationToken))
        {
            return Problems.NotFound();
        }

        return TypedResults.Ok(await ResponseAsync(id, core, fix, tenant, time, cancellationToken));
    }

    private static async Task<Results<Ok<AssignmentResponse>, ValidationProblem, ProblemHttpResult>> Assign(
        Guid id,
        AssignRequest request,
        CoreDbContext core,
        FixDbContext fix,
        ITenantContext tenant,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!await core.Listings.AnyAsync(l => l.Id == id, cancellationToken))
        {
            return Problems.NotFound();
        }

        var me = tenant.UserId!.Value;
        var manager = tenant.Role?.IsAtLeast(MemberRole.Manager) == true;
        var current = await fix.Assignments.SingleOrDefaultAsync(a => a.ListingId == id, cancellationToken);

        if (request.UserId is { } to)
        {
            if (!await DeciderIdsQuery(core).AnyAsync(u => u == to, cancellationToken))
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["userId"] = [ValidationCodes.NotAllowed] });
            }

            // Agents only take what nobody has (or keep their own); moving work between people is a manager's call.
            if (!manager && (to != me || (current is not null && current.AssignedToUserId != me)))
            {
                return Forbidden();
            }
        }
        else if (!manager && current is not null && current.AssignedToUserId != me)
        {
            return Forbidden();
        }

        if (current?.AssignedToUserId != request.UserId)
        {
            var before = current is null ? null : new { current.AssignedToUserId };
            await using var transaction = await core.BeginSharedTransactionAsync(fix, cancellationToken);
            if (current is not null)
            {
                fix.Assignments.Remove(current);
                await fix.SaveChangesAsync(cancellationToken);
            }

            if (request.UserId is { } assignee)
            {
                fix.Assignments.Add(new ListingAssignment { ListingId = id, AssignedToUserId = assignee, AssignedByUserId = me, AssignedAt = time.GetUtcNow() });
                await fix.SaveChangesAsync(cancellationToken);
            }

            audit.Record(core, request.UserId is null ? "fix.listing_unassigned" : "fix.listing_assigned", "listing", id.ToString(),
                before: before, after: request.UserId is null ? null : new { AssignedToUserId = request.UserId });
            await core.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return TypedResults.Ok(await ResponseAsync(id, core, fix, tenant, time, cancellationToken));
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

    /// <summary>Roles that may decide. Roles are stored as text, so the query lists them instead of comparing.</summary>
    private static readonly MemberRole[] Deciders = [MemberRole.Owner, MemberRole.Manager, MemberRole.Agent];

    private static IQueryable<Guid> DeciderIdsQuery(CoreDbContext core) =>
        core.Memberships.AsNoTracking().Where(m => Deciders.Contains(m.Role)).Select(m => m.UserId);

    private static async Task<AssignmentResponse> ResponseAsync(
        Guid id, CoreDbContext core, FixDbContext fix, ITenantContext tenant, TimeProvider time, CancellationToken cancellationToken)
    {
        var assignment = await fix.Assignments.AsNoTracking().SingleOrDefaultAsync(a => a.ListingId == id, cancellationToken);
        var names = assignment is null
            ? []
            : await Proposals.ProposalEndpoints.NamesAsync(core, [assignment.AssignedToUserId, assignment.AssignedByUserId], cancellationToken);
        var reviewing = await ReviewingAsync(core, fix, tenant, time, id, cancellationToken);

        List<TeamMember> candidates = [];
        if (tenant.Role?.IsAtLeast(MemberRole.Manager) == true)
        {
            candidates = await MembersAsync(core, await DeciderIdsQuery(core).ToListAsync(cancellationToken), cancellationToken);
        }
        else if (tenant.Role?.IsAtLeast(MemberRole.Agent) == true && tenant.UserId is { } me)
        {
            candidates = await MembersAsync(core, [me], cancellationToken);
        }

        return new AssignmentResponse(
            id,
            assignment?.AssignedToUserId,
            assignment is null ? null : names.GetValueOrDefault(assignment.AssignedToUserId),
            assignment is null ? null : names.GetValueOrDefault(assignment.AssignedByUserId),
            assignment?.AssignedAt,
            reviewing,
            candidates);
    }

    private static ProblemHttpResult Forbidden() =>
        Problems.WithCode(StatusCodes.Status403Forbidden, ErrorCodes.Forbidden, "Only a manager can give this listing to someone else.");
}
