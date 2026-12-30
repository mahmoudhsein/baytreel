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
public sealed class CoreDbContext : TenantDbContext
{
    public const string Schema = "core";

    public CoreDbContext(DbContextOptions<CoreDbContext> options, ITenantContext tenant)
        : this(options, tenant, platform: false)
    {
    }

    internal CoreDbContext(DbContextOptions<CoreDbContext> options, ITenantContext tenant, bool platform)
        : base(options, tenant, platform)
    {
    }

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
    public DbSet<ProviderCost> ProviderCosts => Set<ProviderCost>();
    public DbSet<Listing> Listings => Set<Listing>();
    public DbSet<ListingPhoto> ListingPhotos => Set<ListingPhoto>();
    public DbSet<ListingSource> ListingSources => Set<ListingSource>();
    public DbSet<SourceListing> SourceListings => Set<SourceListing>();
    public DbSet<ListingVersion> ListingVersions => Set<ListingVersion>();
    public DbSet<SyncRun> SyncRuns => Set<SyncRun>();
    public DbSet<Finding> Findings => Set<Finding>();
    public DbSet<Channels.ChannelRoute> ChannelRoutes => Set<Channels.ChannelRoute>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CoreDbContext).Assembly);
        ApplyTenantFilters(modelBuilder);
    }

    // Platform-wide audit entries (sign-ins, admin actions on users) belong to no agency.
    protected override bool AllowsPlatformRowWithoutAgency(object entity) => entity is AuditEntry;
}
