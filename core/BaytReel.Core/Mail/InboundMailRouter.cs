using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Agencies;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Mail;

/// <param name="AgencyId">The agency the address belongs to.</param>
/// <param name="SenderUserId">The sender's account when they belong to that agency; null for anyone else.</param>
public sealed record InboundRoute(Guid AgencyId, Guid? SenderUserId);

/// <summary>
/// Platform code for inbound email (architecture §6.1): finds the agency an address belongs to and who in it sent
/// the mail, then makes that agency the request's tenant, as a job does, so the module's own context, storage and job
/// queue run with RLS on. Modules never use <see cref="IPlatformDb"/> themselves.
/// </summary>
public sealed class InboundMailRouter(IPlatformDb platformDb, TenantContext tenant)
{
    /// <summary>Enters the agency with this address (<c>{slug}@domain</c>); null when there is no active agency with
    /// <paramref name="product"/> enabled, so the mail is ignored.</summary>
    /// <param name="senderIsTrusted">False when the mail failed the sender check; then nobody counts as a member.</param>
    public async Task<InboundRoute?> EnterAsync(string slug, string? senderEmail, bool senderIsTrusted, Product product, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var agencyId = await db.Agencies.AsNoTracking()
            .Where(a => a.Slug == slug && a.Status == AgencyStatus.Active)
            .Select(a => (Guid?)a.Id).SingleOrDefaultAsync(cancellationToken);
        if (agencyId is not { } id
            || !await db.AgencyProducts.AnyAsync(p => p.AgencyId == id && p.Product == product && p.Enabled, cancellationToken))
        {
            return null;
        }

        Guid? userId = null;
        if (senderIsTrusted && EmailAddress.TryNormalize(senderEmail, out var email))
        {
            userId = await (from m in db.Memberships.AsNoTracking()
                            join u in db.Users.AsNoTracking() on m.UserId equals u.Id
                            where m.AgencyId == id && u.Email == email
                            select (Guid?)u.Id).FirstOrDefaultAsync(cancellationToken);
        }

        tenant.SetAgency(id, userId is null ? null : MemberRole.Staff);
        if (userId is { } user)
        {
            tenant.SetUser(user);
        }

        return new InboundRoute(id, userId);
    }
}
