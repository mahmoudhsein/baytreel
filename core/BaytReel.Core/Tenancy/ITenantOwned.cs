namespace BaytReel.Core.Tenancy;

/// <summary>
/// An entity that belongs to one agency. Its table gets an <c>agency_id</c> column, an EF query
/// filter and a Postgres RLS policy; <c>agency_id</c> is filled from <see cref="ITenantContext"/>
/// on insert.
/// </summary>
public interface ITenantOwned
{
    Guid AgencyId { get; set; }
}
