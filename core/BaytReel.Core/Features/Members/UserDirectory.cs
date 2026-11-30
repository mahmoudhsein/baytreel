using BaytReel.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Features.Members;

/// <summary>Users are global (one person, several agencies), so they are found and created with the platform role.</summary>
public static class UserDirectory
{
    public static async Task<User> FindOrCreateAsync(CoreDbContext platformDb, string phoneNumber, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!platformDb.IsPlatform)
        {
            throw new InvalidOperationException("Users are managed with the platform role.");
        }

        var user = await platformDb.Users.SingleOrDefaultAsync(u => u.PhoneNumber == phoneNumber, cancellationToken);
        if (user is not null)
        {
            return user;
        }

        user = new User { Id = Guid.CreateVersion7(time.GetUtcNow()), PhoneNumber = phoneNumber, CreatedAt = time.GetUtcNow() };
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
            return await platformDb.Users.SingleAsync(u => u.PhoneNumber == phoneNumber, cancellationToken);
        }
    }
}
