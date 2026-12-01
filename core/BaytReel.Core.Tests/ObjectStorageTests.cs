using System.Text;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Tests;

[Collection(ApiCollection.Name)]
public sealed class ObjectStorageTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private IObjectStorage StorageFor(IServiceScope scope, Guid agencyId)
    {
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        return scope.ServiceProvider.GetRequiredService<IObjectStorage>();
    }

    [Fact]
    public void Keys_StartWithTheAgency()
    {
        var agency = Guid.NewGuid();
        var key = StorageKeys.For(agency, "sync", "pages", "50272.html");

        Assert.Equal($"agencies/{agency}/sync/pages/50272.html", key);
        Assert.Equal(agency, StorageKeys.AgencyOf(key));
        Assert.Null(StorageKeys.AgencyOf($"agencies/{agency}/../other/file"));
        Assert.Null(StorageKeys.AgencyOf("videos/file.mp4"));
        Assert.Throws<ArgumentException>(() => StorageKeys.For(agency, "sync", "../escape"));
    }

    [Fact]
    public async Task PutThenRead_RoundTrips()
    {
        var agencyId = Guid.NewGuid();
        using var scope = _factory.Services.CreateScope();
        var storage = StorageFor(scope, agencyId);
        var key = StorageKeys.For(agencyId, "test", "hello.txt");

        await storage.PutAsync(key, new MemoryStream(Encoding.UTF8.GetBytes("hello")), "text/plain", default);

        Assert.Equal(5, await storage.GetSizeAsync(key, default));
        await using (var read = await storage.OpenReadAsync(key, default))
        {
            Assert.Equal("hello", await new StreamReader(read!).ReadToEndAsync());
        }

        using var http = new HttpClient();
        Assert.Equal("hello", await http.GetStringAsync(storage.PresignGet(key)));

        await storage.DeleteAsync([key], default);
        Assert.Null(await storage.GetSizeAsync(key, default));
    }

    [Fact]
    public async Task AnotherAgencysKey_IsRefused()
    {
        using var scope = _factory.Services.CreateScope();
        var storage = StorageFor(scope, Guid.NewGuid());
        var otherKey = StorageKeys.For(Guid.NewGuid(), "test", "secret.txt");

        Assert.Throws<InvalidOperationException>(() => storage.PresignGet(otherKey));
        Assert.Throws<InvalidOperationException>(() => storage.PresignPut(otherKey, "text/plain"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => storage.OpenReadAsync(otherKey, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => storage.DeleteAsync([otherKey], default));
    }

    [Theory]
    [InlineData("")]
    [InlineData("agencies/")]
    [InlineData("agencies/{0}/")]
    [InlineData("agencies/{0}/sync/")]
    [InlineData("agencies/{0}/sync/run")]
    [InlineData("other/{0}/sync/run/")]
    public async Task DeleteFolder_RefusesAnythingWiderThanAModuleFolder(string prefix)
    {
        var store = _factory.Services.GetRequiredService<S3Store>();

        await Assert.ThrowsAsync<ArgumentException>(() => store.DeleteFolderAsync(string.Format(prefix, Guid.NewGuid()), default));
    }
}
