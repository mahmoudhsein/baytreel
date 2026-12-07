using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using BaytReel.Fix.Data;
using BaytReel.Fix.Proposals;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Fix.Comments;

public sealed record CommentRequest(string? Body);

/// <param name="CanDelete">The reader wrote it, or manages the agency.</param>
public sealed record CommentResponse(Guid Id, Guid ListingId, string Body, Guid AuthorUserId, string? AuthorName, DateTimeOffset CreatedAt, bool CanDelete);

/// <summary>
/// Team comments on a listing under review. Everyone in the agency reads them; agents and up write; the author or a
/// manager deletes. Adding and deleting are audited, with the text.
/// </summary>
public static class CommentEndpoints
{
    public const int MaxLength = 1000;

    public static IEndpointRouteBuilder MapCommentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/fix").WithTags("Fix").RequireAgency().RequireProduct(Product.Fix);
        group.MapGet("/listings/{id:guid}/comments", List).WithName("FixListingComments");
        group.MapPost("/listings/{id:guid}/comments", Add).RequireAgency(MemberRole.Agent).WithName("FixAddComment");
        group.MapDelete("/comments/{id:guid}", Delete).RequireAgency(MemberRole.Agent).WithName("FixDeleteComment");
        return app;
    }

    private static async Task<Results<Ok<List<CommentResponse>>, ProblemHttpResult>> List(
        Guid id, CoreDbContext core, FixDbContext fix, ITenantContext tenant, CancellationToken cancellationToken)
    {
        if (!await core.Listings.AnyAsync(l => l.Id == id, cancellationToken))
        {
            return Problems.NotFound();
        }

        var comments = await fix.Comments.AsNoTracking().Where(c => c.ListingId == id)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToListAsync(cancellationToken);
        var names = await ProposalEndpoints.NamesAsync(core, comments.Select(c => c.AuthorUserId), cancellationToken);
        return TypedResults.Ok(comments.Select(c => Response(c, names, tenant)).ToList());
    }

    private static async Task<Results<Ok<CommentResponse>, ValidationProblem, ProblemHttpResult>> Add(
        Guid id,
        CommentRequest request,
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

        var body = request.Body?.Trim();
        if (string.IsNullOrEmpty(body))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["body"] = [ValidationCodes.Required] });
        }

        if (body.Length > MaxLength)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["body"] = [ValidationCodes.TooLong] });
        }

        var now = time.GetUtcNow();
        var comment = new ListingComment { Id = Guid.CreateVersion7(now), ListingId = id, Body = body, AuthorUserId = tenant.UserId!.Value, CreatedAt = now };
        await using var transaction = await core.BeginSharedTransactionAsync(fix, cancellationToken);
        fix.Comments.Add(comment);
        await fix.SaveChangesAsync(cancellationToken);
        audit.Record(core, "fix.comment_added", "listing", id.ToString(), after: new { comment.Id, comment.Body });
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var names = await ProposalEndpoints.NamesAsync(core, [comment.AuthorUserId], cancellationToken);
        return TypedResults.Ok(Response(comment, names, tenant));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> Delete(
        Guid id, CoreDbContext core, FixDbContext fix, ITenantContext tenant, AuditLog audit, CancellationToken cancellationToken)
    {
        var comment = await fix.Comments.SingleOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (comment is null)
        {
            return Problems.NotFound();
        }

        if (!CanDelete(comment, tenant))
        {
            return Problems.WithCode(StatusCodes.Status403Forbidden, ErrorCodes.Forbidden, "Only the author or a manager can delete a comment.");
        }

        await using var transaction = await core.BeginSharedTransactionAsync(fix, cancellationToken);
        fix.Comments.Remove(comment);
        await fix.SaveChangesAsync(cancellationToken);
        audit.Record(core, "fix.comment_deleted", "listing", comment.ListingId.ToString(), before: new { comment.Id, comment.Body, comment.AuthorUserId });
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static bool CanDelete(ListingComment comment, ITenantContext tenant) =>
        comment.AuthorUserId == tenant.UserId || tenant.Role?.IsAtLeast(MemberRole.Manager) == true;

    private static CommentResponse Response(ListingComment c, Dictionary<Guid, string?> names, ITenantContext tenant) =>
        new(c.Id, c.ListingId, c.Body, c.AuthorUserId, names.GetValueOrDefault(c.AuthorUserId), c.CreatedAt, CanDelete(c, tenant));
}
