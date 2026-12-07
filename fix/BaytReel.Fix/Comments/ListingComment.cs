using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Fix.Comments;

/// <summary>
/// A reviewer's note on a listing in the Fix review (architecture §5, "Assignment to a reviewer, comments"), for the
/// team: "owner confirmed it is for rent, I called him". It never changes the listing or a decision.
/// </summary>
public class ListingComment : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public Guid ListingId { get; set; }

    public required string Body { get; set; }

    public Guid AuthorUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public class ListingCommentConfiguration : IEntityTypeConfiguration<ListingComment>
{
    public void Configure(EntityTypeBuilder<ListingComment> builder)
    {
        builder.ToTable("comments");
        builder.HasKey(c => c.Id);
        builder.HasAlternateKey(c => new { c.AgencyId, c.Id });
        builder.HasIndex(c => new { c.AgencyId, c.ListingId, c.CreatedAt });
        builder.Property(c => c.Body).HasMaxLength(CommentEndpoints.MaxLength);
    }
}
