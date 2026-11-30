using System.Text.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Tenancy;

namespace BaytReel.Core.Audit;

/// <summary>Adds audit entries to a context; they are saved with the change they describe.</summary>
public sealed class AuditLog(ITenantContext tenant, TimeProvider time)
{
    public void Record(
        CoreDbContext db,
        string action,
        string? entityType = null,
        string? entityId = null,
        object? before = null,
        object? after = null,
        string? reason = null,
        Guid? agencyId = null,
        bool byPlatformAdmin = false)
    {
        db.AuditLog.Add(new AuditEntry
        {
            Id = Guid.CreateVersion7(time.GetUtcNow()),
            AgencyId = agencyId ?? tenant.AgencyId ?? Guid.Empty,
            At = time.GetUtcNow(),
            ActorUserId = tenant.UserId,
            ByPlatformAdmin = byPlatformAdmin,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            Before = before is null ? null : JsonSerializer.SerializeToDocument(before, JsonDefaults.Options),
            After = after is null ? null : JsonSerializer.SerializeToDocument(after, JsonDefaults.Options),
            Reason = reason,
        });
    }
}
