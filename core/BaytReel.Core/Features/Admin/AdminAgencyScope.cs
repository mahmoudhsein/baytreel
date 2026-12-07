using BaytReel.Core.Data;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Features.Admin;

/// <summary>
/// Lets a platform-admin endpoint of a product module (for example the Fix quote) work inside one agency the way a job
/// does: the request's tenant becomes that agency, so the module's own context runs as the app role with RLS on it,
/// and audit entries land in that agency's log with the admin as the actor. Nothing bypasses RLS and no module needs
/// <see cref="IPlatformDb"/>. Use it only behind <c>RequirePlatformAdmin()</c>, under <c>/api/admin</c> (which never
/// reads the agency header, so the tenant is still unset).
/// </summary>
public sealed class AdminAgencyScope(IPlatformDb platformDb, TenantContext tenant)
{
    /// <summary>Enters the agency; false when it doesn't exist or, given <paramref name="product"/>, doesn't have it enabled.</summary>
    public async Task<bool> EnterAsync(Guid agencyId, Product? product, CancellationToken cancellationToken)
    {
        await using (var db = platformDb.Create())
        {
            var exists = product is { } p
                ? await db.AgencyProducts.AnyAsync(a => a.AgencyId == agencyId && a.Product == p && a.Enabled, cancellationToken)
                : await db.Agencies.AnyAsync(a => a.Id == agencyId, cancellationToken);
            if (!exists)
            {
                return false;
            }
        }

        tenant.SetAgency(agencyId);
        return true;
    }
}
