using BaytReel.Core.Data;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BaytReel.Assistant.Data;

/// <summary>For <c>dotnet ef migrations add --project studio/BaytReel.Assistant</c>; no database connection is needed.</summary>
internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<AssistantDbContext>
{
    public AssistantDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AssistantDbContext>();
        options.UseBaytReelNpgsql("Host=localhost;Database=baytreel;Username=baytreel", AssistantDbContext.Schema);
        return new AssistantDbContext(options.Options, new TenantContext(), platform: true);
    }
}
