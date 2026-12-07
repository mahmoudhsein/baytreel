using BaytReel.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Features.Members;

/// <summary>Users are global (one person, several agencies), so they are found and created with the platform role.</summary>
public static class UserDirectory
{
    /// <param name="email">A normalized address (<see cref="Common.EmailAddress.TryNormalize"/>).</param>
    public static async Task<User> FindOrCreateAsync(CoreDbContext platformDb, string email, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!platformDb.IsPlatform)
        {
            throw new InvalidOperationException("Users are managed with the platform role.");
        }

        var user = await platformDb.Users.SingleOrDefaultAsync(u => u.Email == email, cancellationToken);
        if (user is not null)
        {
            return user;
        }

        user = new User { Id = Guid.CreateVersion7(time.GetUtcNow()), Email = email, CreatedAt = time.GetUtcNow() };
        platformDb.Users.Add(user);
        try
        {
            await platformDb.SaveChangesAsync(cancellationToken);
            return user;
        }
        catch (DbUpdateException)
        {
            // Created at the same moment by another request.
            platformDb.Entry(user).State = EntityState.Detached;
            return await platformDb.Users.SingleAsync(u => u.Email == email, cancellationToken);
        }
    }

    /// <summary>The user with this sign-in email, if there is one.</summary>
    public static Task<User?> FindAsync(CoreDbContext platformDb, string email, CancellationToken cancellationToken) =>
        platformDb.IsPlatform
            ? platformDb.Users.SingleOrDefaultAsync(u => u.Email == email, cancellationToken)
            : throw new InvalidOperationException("Users are managed with the platform role.");
}
