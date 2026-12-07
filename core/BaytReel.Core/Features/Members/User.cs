using BaytReel.Core.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Features.Members;

/// <summary>A person who signs in with an emailed code. Belongs to agencies through memberships.</summary>
public class User
{
    public Guid Id { get; set; }

    /// <summary>The sign-in address, normalized (<see cref="EmailAddress"/>). Null only for people added before
    /// sign-in moved to email, until a platform admin gives them one (architecture §4.2).</summary>
    public string? Email { get; set; }

    /// <summary>E.164. The number people signed in with before sign-in moved to email; no longer used to sign in,
    /// kept so a platform admin can tell who an account without an email belongs to.</summary>
    public string? PhoneNumber { get; set; }

    public string? Name { get; set; }

    /// <summary>"en" or "ar".</summary>
    public string Language { get; set; } = "en";

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? LastSignInAt { get; set; }
}

public class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.HasIndex(u => u.Email).IsUnique();
        builder.Property(u => u.Email).HasMaxLength(EmailAddress.MaxLength);
        builder.HasIndex(u => u.PhoneNumber).IsUnique();
        builder.Property(u => u.PhoneNumber).HasMaxLength(16);
        builder.Property(u => u.Name).HasMaxLength(120);
        builder.Property(u => u.Language).HasMaxLength(2);
    }
}
