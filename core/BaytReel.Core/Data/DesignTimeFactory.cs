using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BaytReel.Core.Data;

/// <summary>For <c>dotnet ef migrations add</c>; no database connection is needed to add a migration.</summary>
internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<CoreDbContext>
{
    public CoreDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<CoreDbContext>();
        DatabaseSetup.Configure(options, "Host=localhost;Database=baytreel;Username=baytreel");
        return new CoreDbContext(options.Options, new TenantContext(), platform: true);
    }
}
