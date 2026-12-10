using BaytReel.Core.Data;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BaytReel.Studio.Data;

/// <summary>For <c>dotnet ef migrations add --project studio/BaytReel.Studio</c>; no database connection is needed.</summary>
internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<StudioDbContext>
{
    public StudioDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<StudioDbContext>();
        options.UseBaytReelNpgsql("Host=localhost;Database=baytreel;Username=baytreel", StudioDbContext.Schema);
        return new StudioDbContext(options.Options, new TenantContext(), platform: true);
    }
}
