using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Fix.Assignments;

/// <summary>
/// Who on the team reviews a listing in the Fix review (architecture §5, "Assignment to a reviewer"): at most one
/// person per listing. It only organises the work; anyone who may decide still can.
/// </summary>
public class ListingAssignment : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid ListingId { get; set; }

    public Guid AssignedToUserId { get; set; }

    public Guid AssignedByUserId { get; set; }

    public DateTimeOffset AssignedAt { get; set; }
}

/// <summary>
/// The listing a person last had open in the Fix review and when, so others see who is reviewing what. One row per
/// person, replaced as they move on; a row older than <see cref="AssignmentEndpoints.PresenceWindow"/> means they left.
/// </summary>
public class ReviewPresence : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid UserId { get; set; }

    public Guid ListingId { get; set; }

    public DateTimeOffset SeenAt { get; set; }
}

public class ListingAssignmentConfiguration : IEntityTypeConfiguration<ListingAssignment>
{
    public void Configure(EntityTypeBuilder<ListingAssignment> builder)
    {
        builder.ToTable("assignments");
        builder.HasKey(a => new { a.AgencyId, a.ListingId });
        builder.HasIndex(a => new { a.AgencyId, a.AssignedToUserId });
    }
}

public class ReviewPresenceConfiguration : IEntityTypeConfiguration<ReviewPresence>
{
    public void Configure(EntityTypeBuilder<ReviewPresence> builder)
    {
        builder.ToTable("review_presence");
        builder.HasKey(p => new { p.AgencyId, p.UserId });
        builder.HasIndex(p => new { p.AgencyId, p.ListingId });
    }
}
