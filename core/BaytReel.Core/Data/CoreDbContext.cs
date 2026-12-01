using System.Linq.Expressions;
using BaytReel.Core.Ai;
using BaytReel.Core.Audit;
using BaytReel.Core.Checks;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Features.Agencies;
using BaytReel.Core.Features.Auth;
using BaytReel.Core.Features.Members;
using BaytReel.Core.Jobs;
using BaytReel.Core.Listings;
using BaytReel.Core.Sources;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Data;

/// <summary>
/// The core schema. Used two ways: as the app role for a tenant (RLS applies, EF filters on top),
/// or, through <see cref="IPlatformDb"/>, as the platform role for work that spans agencies
/// (sign-in, admin pages, the scheduler).
/// </summary>
public sealed class CoreDbContext : DbContext
{
    public const string Schema = "core";

    private readonly ITenantContext _tenant;
    private readonly bool _platform;

    public CoreDbContext(DbContextOptions<CoreDbContext> options, ITenantContext tenant)
        : this(options, tenant, platform: false)
    {
    }

    internal CoreDbContext(DbContextOptions<CoreDbContext> options, ITenantContext tenant, bool platform)
        : base(options)
    {
        _tenant = tenant;
        _platform = platform;
    }

    /// <summary>True when this context connects as the platform role (no tenant filters).</summary>
    public bool IsPlatform => _platform;

    // Read by the query filters; EF evaluates them per context instance.
    private Guid? CurrentAgencyId => _tenant.AgencyId;

    public DbSet<Agency> Agencies => Set<Agency>();
    public DbSet<AgencyProfile> AgencyProfiles => Set<AgencyProfile>();
    public DbSet<AgencyProduct> AgencyProducts => Set<AgencyProduct>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Membership> Memberships => Set<Membership>();
    public DbSet<OtpCode> OtpCodes => Set<OtpCode>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<Impersonation> Impersonations => Set<Impersonation>();
    public DbSet<AuditEntry> AuditLog => Set<AuditEntry>();
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<Schedule> Schedules => Set<Schedule>();
    public DbSet<AiCall> AiCalls => Set<AiCall>();
    public DbSet<Listing> Listings => Set<Listing>();
    public DbSet<ListingPhoto> ListingPhotos => Set<ListingPhoto>();
    public DbSet<ListingSource> ListingSources => Set<ListingSource>();
    public DbSet<SourceListing> SourceListings => Set<SourceListing>();
    public DbSet<ListingVersion> ListingVersions => Set<ListingVersion>();
    public DbSet<SyncRun> SyncRuns => Set<SyncRun>();
    public DbSet<Finding> Findings => Set<Finding>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CoreDbContext).Assembly);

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
        var platform = Expression.Field(self, nameof(_platform));
        var agencyId = Expression.Convert(Expression.Property(e, nameof(ITenantOwned.AgencyId)), typeof(Guid?));
        var current = Expression.Property(self, nameof(CurrentAgencyId));
        return Expression.Lambda(Expression.OrElse(platform, Expression.Equal(agencyId, current)), e);
    }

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
                // Platform-wide audit entries (sign-ins, admin actions on users) belong to no agency.
                if (entry.Entity.AgencyId == Guid.Empty && entry.Entity is not AuditEntry)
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
