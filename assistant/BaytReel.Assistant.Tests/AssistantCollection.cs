using BaytReel.Core.Tests.Infrastructure;

namespace BaytReel.Assistant.Tests;

/// <summary>The core test fixture (one Postgres and one S3 container for this assembly's run).</summary>
[CollectionDefinition(Name)]
public sealed class AssistantCollection : ICollectionFixture<ApiFixture>
{
    public const string Name = "assistant";
}
