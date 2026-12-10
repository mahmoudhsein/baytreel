using BaytReel.Core.Tests.Infrastructure;

namespace BaytReel.Studio.Tests;

/// <summary>The core test fixture (one Postgres and one S3 container for this assembly's run).</summary>
[CollectionDefinition(Name)]
public sealed class StudioCollection : ICollectionFixture<ApiFixture>
{
    public const string Name = "studio";
}
