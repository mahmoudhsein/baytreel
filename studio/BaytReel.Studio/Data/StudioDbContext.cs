using BaytReel.Core.Data;
using BaytReel.Core.Tenancy;
using BaytReel.Studio.Drafts;
using BaytReel.Studio.Social;
using BaytReel.Studio.Social.Share;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Studio.Data;

/// <summary>The studio schema: Studio's own tables, with their own migrations history. App role only.</summary>
public sealed class StudioDbContext(DbContextOptions<StudioDbContext> options, ITenantContext tenant, bool platform)
    : TenantDbContext(options, tenant, platform)
{
    public const string Schema = "studio";

    public DbSet<Draft> Drafts => Set<Draft>();

    public DbSet<DraftPhoto> DraftPhotos => Set<DraftPhoto>();

    public DbSet<DraftVoiceNote> VoiceNotes => Set<DraftVoiceNote>();

    public DbSet<SocialPost> SocialPosts => Set<SocialPost>();

    public DbSet<ZernioProfile> ZernioProfiles => Set<ZernioProfile>();

    public DbSet<SocialAccount> SocialAccounts => Set<SocialAccount>();

    public DbSet<SocialPublication> SocialPublications => Set<SocialPublication>();

    public DbSet<SocialWebhookEvent> SocialWebhookEvents => Set<SocialWebhookEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(StudioDbContext).Assembly);
        ApplyTenantFilters(modelBuilder);
    }
}
