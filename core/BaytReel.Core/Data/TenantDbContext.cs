using System.Linq.Expressions;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Data;

/// <summary>
/// Shared by the core and the product modules' contexts: an EF query filter on every
/// <see cref="ITenantOwned"/> entity (RLS does the real isolation underneath), and new rows stamped
/// with the current agency, refusing a row for another agency.
/// </summary>
public abstract class TenantDbContext : DbContext
{
    private readonly ITenantContext _tenant;
    private readonly bool _platform;

    protected TenantDbContext(DbContextOptions options, ITenantContext tenant, bool platform)
        : base(options)
    {
        _tenant = tenant;
        _platform = platform;
    }

    /// <summary>True when this context connects as the platform role (no tenant filters).</summary>
    public bool IsPlatform => _platform;

    // Read by the query filters; EF evaluates them per context instance.
    private Guid? CurrentAgencyId => _tenant.AgencyId;

    /// <summary>Call at the end of <c>OnModelCreating</c>, after the entities are configured.</summary>
    protected void ApplyTenantFilters(ModelBuilder modelBuilder)
    {
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            if (typeof(ITenantOwned).IsAssignableFrom(entity.ClrType))
            {
                modelBuilder.Entity(entity.ClrType).HasQueryFilter(TenantFilter(entity.ClrType));
            }
        }
    }

    private LambdaExpression TenantFilter(Type type)
    {
        // e => this._platform || e.AgencyId == this.CurrentAgencyId
        var e = Expression.Parameter(type, "e");
        var self = Expression.Constant(this);
        var platform = Expression.Field(self, typeof(TenantDbContext).GetField(nameof(_platform), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!);
        var agencyId = Expression.Convert(Expression.Property(e, nameof(ITenantOwned.AgencyId)), typeof(Guid?));
        var current = Expression.Property(self, typeof(TenantDbContext).GetProperty(nameof(CurrentAgencyId), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!);
        return Expression.Lambda(Expression.OrElse(platform, Expression.Equal(agencyId, current)), e);
    }

    /// <summary>Platform code may save a row of this type with no agency (platform-wide audit entries).</summary>
    protected virtual bool AllowsPlatformRowWithoutAgency(object entity) => false;

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampTenant();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampTenant();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>New tenant rows get the current agency; a row for another agency is refused.</summary>
    private void StampTenant()
    {
        foreach (var entry in ChangeTracker.Entries<ITenantOwned>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            if (_platform)
            {
                if (entry.Entity.AgencyId == Guid.Empty && !AllowsPlatformRowWithoutAgency(entry.Entity))
                {
                    throw new InvalidOperationException($"{entry.Metadata.ClrType.Name} saved by platform code needs an explicit AgencyId.");
                }

                continue;
            }

            var current = _tenant.AgencyId
                ?? throw new InvalidOperationException($"Cannot save {entry.Metadata.ClrType.Name} without a tenant.");
            if (entry.Entity.AgencyId == Guid.Empty)
            {
                entry.Entity.AgencyId = current;
            }
            else if (entry.Entity.AgencyId != current)
            {
                throw new InvalidOperationException($"Cannot save {entry.Metadata.ClrType.Name} for another agency.");
            }
        }
    }
}
