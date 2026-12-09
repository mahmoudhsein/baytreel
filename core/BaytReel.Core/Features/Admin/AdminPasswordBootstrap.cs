using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Auth;
using BaytReel.Core.Features.Members;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Admin;

/// <summary>
/// Lets a platform admin sign in with email and password without any email service (architecture §4.2). When
/// <c>Admin:BootstrapPassword</c> is set, every address in <c>Admin:Emails</c> that has no password yet gets it at
/// API start (the account is created if needed). It never replaces an existing password, so after the first
/// sign-in the admin changes it under Your account and the setting can be removed.
/// </summary>
public sealed class AdminPasswordBootstrap(
    IServiceScopeFactory scopes, IOptions<AdminOptions> options, PasswordHasher passwords, TimeProvider time, ILogger<AdminPasswordBootstrap> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RunAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The admin bootstrap password couldn't be applied");
        }
    }

    /// <returns>How many admin accounts got a password.</returns>
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var password = options.Value.BootstrapPassword;
        if (string.IsNullOrEmpty(password))
        {
            return 0;
        }

        if (passwords.Problem(password) is { } problem)
        {
            logger.LogWarning("Admin:BootstrapPassword is not usable ({Problem}); no admin password was set", problem);
            return 0;
        }

        var emails = options.Value.Emails.Select(e => EmailAddress.TryNormalize(e, out var normalized) ? normalized : null)
            .Where(e => e is not null).Distinct().ToList();
        var count = 0;
        await using var scope = scopes.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
        foreach (var email in emails)
        {
            var user = await UserDirectory.FindOrCreateAsync(db, email!, time, cancellationToken);
            if (user.PasswordHash is not null)
            {
                continue;
            }

            user.PasswordHash = passwords.Hash(password);
            user.Name ??= "BaytReel admin";
            audit.Record(db, "auth.admin_password_bootstrapped", "user", user.Id.ToString(), agencyId: Guid.Empty);
            await db.SaveChangesAsync(cancellationToken);
            count++;
        }

        if (count > 0)
        {
            logger.LogInformation("Admin:BootstrapPassword set the first password for {Count} admin account(s)", count);
        }

        return count;
    }
}
