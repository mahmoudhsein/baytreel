using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Agencies;
using BaytReel.Core.Features.Members;
using BaytReel.Core.Jobs;
using BaytReel.Core.Listings;
using BaytReel.Core.Products;
using BaytReel.Core.Sources;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Demo;

/// <summary>
/// Creates the demo agency once (found by its slug): the demo user as its owner, Fix enabled with a small AI
/// budget, and a file source holding fictional listings (<c>demo-listings.jsonl</c>), then queues its first
/// sync, which runs the checks. Everything after that is the normal pipeline. To start the demo over, an admin
/// deletes the demo agency; the next API start creates it again.
/// </summary>
public sealed partial class DemoSeeder(
    IServiceScopeFactory scopes, IOptions<DemoOptions> options, DemoAccount demo, TimeProvider time, ILogger<DemoSeeder> logger) : BackgroundService
{
    public const string ListingsResource = "BaytReel.Demo.demo-listings.jsonl";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await SeedAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The demo agency couldn't be created");
        }
    }

    /// <summary>Returns the demo agency's id when it was created now, null when it already existed.</summary>
    public async Task<Guid?> SeedAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        await using var db = services.GetRequiredService<IPlatformDb>().Create();
        var email = demo.Email ?? throw new InvalidOperationException("The demo is enabled without a valid Demo:Email.");
        if (await db.Agencies.AsNoTracking().SingleOrDefaultAsync(a => a.Slug == settings.AgencySlug, cancellationToken) is { } existing)
        {
            var owned = await db.Memberships.AnyAsync(
                m => m.AgencyId == existing.Id && m.Role == MemberRole.Staff && db.Users.Any(u => u.Id == m.UserId && u.Email == email), cancellationToken);
            if (!owned && await db.AuditLog.AnyAsync(e => e.AgencyId == existing.Id && e.Action == "demo.agency_created", cancellationToken))
            {
                // This seeder made the agency for the demo account's earlier sign-in (a phone number, before
                // sign-in moved to email, or another Demo:Email): the demo email becomes its owner too.
                await AdoptAsync(db, existing.Id, email, services.GetRequiredService<AuditLog>(), cancellationToken);
            }
            else if (!owned)
            {
                // A real agency took the slug: never touch it; the demo needs another Demo:AgencySlug.
                logger.LogWarning("Demo:AgencySlug is taken by an agency the demo user doesn't own; no demo agency was created");
            }

            return null;
        }

        var now = time.GetUtcNow();
        var user = await UserDirectory.FindOrCreateAsync(db, email, time, cancellationToken);
        user.Name ??= "Demo user";

        var agency = new Agency { Id = Guid.CreateVersion7(now), Name = settings.AgencyName, Slug = settings.AgencySlug, SignUpCode = Auth.AgencyCodes.New(settings.AgencySlug), CreatedAt = now };
        db.Agencies.Add(agency);
        db.AgencyProfiles.Add(new AgencyProfile
        {
            AgencyId = agency.Id,
            DisplayNameEn = settings.AgencyName,
            DisplayNameAr = "سيدار كوست العقارية (تجريبي)",
            AddressLine = "Fictional demo agency",
            RefPattern = @"^CS\d{4}$",
            UpdatedAt = now,
        });
        db.Memberships.Add(new Membership
        {
            AgencyId = agency.Id,
            Id = Guid.CreateVersion7(now),
            UserId = user.Id,
            Role = MemberRole.Staff,
            DisplayName = "Demo user",
            CreatedAt = now,
        });
        db.AgencyProducts.Add(new AgencyProduct
        {
            AgencyId = agency.Id,
            Product = Product.Fix,
            Enabled = true,
            Plan = "demo",
            Limits = new() { [ProductLimits.AiBudgetUsd] = settings.AiBudgetUsd },
            StartsAt = now,
        });

        var source = new ListingSource
        {
            AgencyId = agency.Id,
            Id = Guid.CreateVersion7(now),
            Kind = ListingSourceKind.File,
            Name = "Demo listings",
            Config = new()
            {
                ["dealTypeMap"] = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["Rental"] = "rent", ["Sale"] = "sale" }),
            },
            CreatedAt = now,
            CurrentFileUploadedAt = now,
            CurrentFileName = "demo-listings.jsonl",
        };
        source.CurrentFileKey = $"agencies/{agency.Id:D}/imports/{source.Id:N}/{Guid.CreateVersion7(now):N}.jsonl";
        db.ListingSources.Add(source);

        // The file goes first: if saving the rows fails, only an unreferenced object is left behind.
        using (var file = new MemoryStream(Encoding.UTF8.GetBytes(ListingsFile(settings.PublicUrl, now))))
        {
            await services.GetRequiredService<S3Store>().PutAsync(source.CurrentFileKey, file, "application/x-ndjson", cancellationToken);
        }

        services.GetRequiredService<AuditLog>().Record(db, "demo.agency_created", "agency", agency.Id.ToString(),
            after: new { agency.Name, agency.Slug, OwnerUserId = user.Id }, agencyId: agency.Id, byPlatformAdmin: true);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Another API replica created it first.
            return null;
        }

        await services.GetRequiredService<IPlatformJobQueue>().EnqueueAsync(agency.Id, new SyncSource(source.Id),
            new EnqueueOptions { Priority = JobPriority.Normal, IdempotencyKey = $"demo_sync:{source.Id:N}" }, cancellationToken);
        logger.LogWarning("Demo agency {AgencyId} created; its first sync is queued", agency.Id);
        return agency.Id;
    }

    private async Task AdoptAsync(CoreDbContext db, Guid agencyId, string email, AuditLog audit, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var user = await UserDirectory.FindOrCreateAsync(db, email, time, cancellationToken);
        user.Name ??= "Demo user";
        var membership = new Membership
        {
            AgencyId = agencyId,
            Id = Guid.CreateVersion7(now),
            UserId = user.Id,
            Role = MemberRole.Staff,
            DisplayName = "Demo user",
            CreatedAt = now,
        };
        db.Memberships.Add(membership);
        audit.Record(db, "demo.owner_added", "membership", membership.Id.ToString(),
            after: new { membership.UserId, membership.Role }, agencyId: agencyId, byPlatformAdmin: true);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            logger.LogWarning("The demo email now owns the existing demo agency {AgencyId}", agencyId);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Another API replica added it first.
        }
    }

    /// <summary>
    /// The embedded listings with their placeholders filled in: <c>{publicUrl}</c> (photo addresses; without one
    /// the photos are dropped as relative) and <c>{listedOn:N}</c>, a date N days ago, so the demo never ages.
    /// </summary>
    internal static string ListingsFile(string publicUrl, DateTimeOffset now)
    {
        using var stream = typeof(DemoSeeder).Assembly.GetManifestResourceStream(ListingsResource)
            ?? throw new InvalidOperationException($"Missing resource {ListingsResource}.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var text = reader.ReadToEnd().Replace("{publicUrl}", publicUrl.TrimEnd('/'), StringComparison.Ordinal);
        return ListedOn().Replace(text, m =>
            now.AddDays(-int.Parse(m.Groups["days"].Value, CultureInfo.InvariantCulture)).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));
    }

    [GeneratedRegex(@"\{listedOn:(?<days>\d{1,4})\}")]
    private static partial Regex ListedOn();
}
