using BaytReel.Core.Data;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BaytReel.Fix.Data;

/// <summary>For <c>dotnet ef migrations add --project fix/BaytReel.Fix</c>; no database connection is needed.</summary>
internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<FixDbContext>
{
    public FixDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<FixDbContext>();
        options.UseBaytReelNpgsql("Host=localhost;Database=baytreel;Username=baytreel", FixDbContext.Schema);
        return new FixDbContext(options.Options, new TenantContext(), platform: true);
    }
}
