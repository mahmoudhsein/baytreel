using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace BaytReel.Core.Data;

/// <summary>
/// Creates contexts that connect as the platform role, which RLS policies let see every agency.
/// Use only for work that spans agencies: sign-in, platform admin, the scheduler. Product modules
/// never use it.
/// </summary>
public interface IPlatformDb
{
    CoreDbContext Create();
}

internal sealed class PlatformDb(IConfiguration configuration, ITenantContext tenant) : IPlatformDb
{
    public CoreDbContext Create()
    {
        var options = new DbContextOptionsBuilder<CoreDbContext>();
        DatabaseSetup.Configure(options, configuration.GetConnectionString(DatabaseSetup.PlatformConnection) ?? "");
        return new CoreDbContext(options.Options, tenant, platform: true);
    }
}
