using BaytReel.Assistant.Leads;
using BaytReel.Assistant.Settings;
using BaytReel.Assistant.WhatsApp;
using BaytReel.Core.Data;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Assistant.Data;

/// <summary>The assistant schema: Assistant's own tables, with their own migrations history. App role only.</summary>
public sealed class AssistantDbContext(DbContextOptions<AssistantDbContext> options, ITenantContext tenant, bool platform)
    : TenantDbContext(options, tenant, platform)
{
    public const string Schema = "assistant";

    public DbSet<Lead> Leads => Set<Lead>();

    public DbSet<LeadMessage> LeadMessages => Set<LeadMessage>();

    public DbSet<LeadMatch> LeadMatches => Set<LeadMatch>();

    public DbSet<AssistantSettings> Settings => Set<AssistantSettings>();

    public DbSet<WhatsAppAccount> WhatsAppAccounts => Set<WhatsAppAccount>();

    public DbSet<ZernioAccount> ZernioAccounts => Set<ZernioAccount>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AssistantDbContext).Assembly);
        ApplyTenantFilters(modelBuilder);
    }
}
