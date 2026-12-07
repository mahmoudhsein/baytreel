using BaytReel.Core.Data;
using BaytReel.Core.Tenancy;
using BaytReel.Fix.AiReview;
using BaytReel.Fix.Assignments;
using BaytReel.Fix.Comments;
using BaytReel.Fix.Engagements;
using BaytReel.Fix.Exports;
using BaytReel.Fix.Proposals;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Fix.Data;

/// <summary>The fix schema: Fix's own tables, with their own migrations history. App role only.</summary>
public sealed class FixDbContext(DbContextOptions<FixDbContext> options, ITenantContext tenant, bool platform)
    : TenantDbContext(options, tenant, platform)
{
    public const string Schema = "fix";

    public DbSet<Proposal> Proposals => Set<Proposal>();

    public DbSet<FixExport> Exports => Set<FixExport>();

    public DbSet<ListingComment> Comments => Set<ListingComment>();

    public DbSet<FixEngagement> Engagements => Set<FixEngagement>();

    public DbSet<ListingAssignment> Assignments => Set<ListingAssignment>();

    public DbSet<ReviewPresence> Presence => Set<ReviewPresence>();

    public DbSet<AiReviewRun> AiReviewRuns => Set<AiReviewRun>();

    public DbSet<AiReviewedListing> AiReviewedListings => Set<AiReviewedListing>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(FixDbContext).Assembly);
        ApplyTenantFilters(modelBuilder);
    }
}
