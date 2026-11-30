using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Features.Members;

/// <summary>A person who signs in with their phone. Belongs to agencies through memberships.</summary>
public class User
{
    public Guid Id { get; set; }

    /// <summary>E.164.</summary>
    public required string PhoneNumber { get; set; }

    public string? Name { get; set; }

    /// <summary>"en", "ar" or "fr".</summary>
    public string Language { get; set; } = "en";

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? LastSignInAt { get; set; }
}

public class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.HasIndex(u => u.PhoneNumber).IsUnique();
        builder.Property(u => u.PhoneNumber).HasMaxLength(16);
        builder.Property(u => u.Name).HasMaxLength(120);
        builder.Property(u => u.Language).HasMaxLength(2);
    }
}
