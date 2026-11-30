using System.Text.Json;
using BaytReel.Core.Common;

namespace BaytReel.Core.Tests;

public class JsonDefaultsTests
{
    public enum SampleStatus { Active, PossiblyRemoved }

    [Theory]
    [InlineData(SampleStatus.Active, "\"active\"")]
    [InlineData(SampleStatus.PossiblyRemoved, "\"possibly_removed\"")]
    public void Enums_AreLowercaseStrings(SampleStatus value, string json)
    {
        Assert.Equal(json, JsonSerializer.Serialize(value, JsonDefaults.Options));
        Assert.Equal(value, JsonSerializer.Deserialize<SampleStatus>(json, JsonDefaults.Options));
    }

    [Fact]
    public void Enums_RejectNumbers()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SampleStatus>("1", JsonDefaults.Options));
    }
}
