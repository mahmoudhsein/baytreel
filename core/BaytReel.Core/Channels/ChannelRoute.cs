using BaytReel.Core.Data;
using BaytReel.Core.Features.Agencies;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Channels;

/// <summary>
/// Which agency a public webhook address belongs to (architecture §7.1): a random key in the address of an agency's
/// WhatsApp webhook. A product writes its agency's key; <see cref="ChannelRouter"/> reads them across agencies.
/// </summary>
public class ChannelRoute : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    /// <summary>"whatsapp".</summary>
    public required string Channel { get; set; }

    /// <summary>The random key in the webhook address. Unique across agencies on purpose: it is how the agency is found.</summary>
    public required string Key { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public class ChannelRouteConfiguration : IEntityTypeConfiguration<ChannelRoute>
{
    public void Configure(EntityTypeBuilder<ChannelRoute> builder)
    {
        builder.ToTable("channel_routes");
        builder.HasKey(r => r.Id);
        builder.HasIndex(r => new { r.Channel, r.Key }).IsUnique();
        builder.HasIndex(r => new { r.AgencyId, r.Channel }).IsUnique();
        builder.HasOne<Agency>().WithMany().HasForeignKey(r => r.AgencyId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(r => r.Channel).HasMaxLength(30);
        builder.Property(r => r.Key).HasMaxLength(64);
    }
}

/// <summary>
/// Platform code for webhooks a third party calls (Meta): finds the agency a webhook key belongs to and makes it the
/// request's tenant, as a job does, so the module's own context and job queue run with RLS on. Modules never use
/// <see cref="IPlatformDb"/> themselves.
/// </summary>
public sealed class ChannelRouter(IPlatformDb platformDb, TenantContext tenant)
{
    /// <summary>Enters the agency of an active route with <paramref name="product"/> enabled; false when there is none.</summary>
    public async Task<bool> EnterAsync(string channel, string key, Product product, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var agencyId = await (from r in db.Set<ChannelRoute>().AsNoTracking()
                              join a in db.Agencies.AsNoTracking() on r.AgencyId equals a.Id
                              where r.Channel == channel && r.Key == key && a.Status == AgencyStatus.Active
                              select (Guid?)a.Id).SingleOrDefaultAsync(cancellationToken);
        if (agencyId is not { } id
            || !await db.AgencyProducts.AnyAsync(p => p.AgencyId == id && p.Product == product && p.Enabled, cancellationToken))
        {
            return false;
        }

        tenant.SetAgency(id);
        return true;
    }
}
