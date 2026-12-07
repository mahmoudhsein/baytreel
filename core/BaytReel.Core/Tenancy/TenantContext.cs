namespace BaytReel.Core.Tenancy;

/// <summary>
/// Who the current request or job acts for. Set by the API's tenant middleware from the signed-in
/// user's selected agency, or by the worker from the job row; never from a request body.
/// </summary>
public interface ITenantContext
{
    /// <summary>The agency whose data may be read and written, or null when none is selected.</summary>
    Guid? AgencyId { get; }

    /// <summary>The signed-in user, or null for anonymous requests and jobs.</summary>
    Guid? UserId { get; }

    /// <summary>The user's role in <see cref="AgencyId"/>, when a user acts for an agency.</summary>
    MemberRole? Role { get; }

    /// <summary>A platform admin viewing the agency for support: read-only, every request audited.</summary>
    Guid? ImpersonationId { get; }
}

/// <summary>Scoped, settable implementation. Only tenancy code (middleware, job runner) sets it.</summary>
public sealed class TenantContext : ITenantContext
{
    public Guid? AgencyId { get; private set; }

    public Guid? UserId { get; private set; }

    public MemberRole? Role { get; private set; }

    public Guid? ImpersonationId { get; private set; }

    public void SetImpersonation(Guid impersonationId) => ImpersonationId = impersonationId;

    public void SetUser(Guid userId) => UserId = userId;

    public void SetAgency(Guid agencyId, MemberRole? role = null)
    {
        if (AgencyId is { } current && current != agencyId)
        {
            throw new InvalidOperationException("The tenant of a request or job cannot change once set.");
        }

        AgencyId = agencyId;
        Role = role;
    }

    public void SetRole(MemberRole role) => Role = role;
}

/// <summary>
/// What someone may do in an agency, from most to least. Agencies have one role today: every member is
/// <see cref="Staff"/> and can do everything (sync, review, approve, bulk approve, export, members). A
/// manager-approval role may come later if agencies ask (architecture §4.2); it would slot in between, and endpoints
/// already state the least role they need.
/// </summary>
public enum MemberRole
{
    /// <summary>A member of the agency: everything the agency's products offer.</summary>
    Staff = 0,

    /// <summary>Reads only. Never stored on a membership: it is a platform admin's support view.</summary>
    Viewer = 1,
}

public static class MemberRoles
{
    /// <summary>True when <paramref name="role"/> is <paramref name="minimum"/> or more powerful.</summary>
    public static bool IsAtLeast(this MemberRole role, MemberRole minimum) => role <= minimum;
}
