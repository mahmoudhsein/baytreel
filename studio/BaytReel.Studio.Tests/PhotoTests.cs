using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Products;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Studio.Drafts;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Studio.Tests;

[Collection(StudioCollection.Name)]
public sealed class PhotoTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, 0x4A, 0x46, 0x49, 0x46, 0, 1, 1, 0, 0, 1, 0, 1, 0, 0];

    private async Task<(PhotoUploadResponse Upload, HttpResponseMessage Complete)> UploadAsync(TestAgency agency, byte[] bytes, string contentType = "image/jpeg")
    {
        var start = await agency.Owner.PostAsJsonAsync("/api/studio/photos", new { contentType, sizeBytes = bytes.Length });
        start.EnsureSuccessStatusCode();
        var upload = (await start.Content.ReadFromJsonAsync<PhotoUploadResponse>(JsonDefaults.Options))!;
        using var http = new HttpClient();
        var put = new ByteArrayContent(bytes);
        put.Headers.ContentType = new MediaTypeHeaderValue(upload.ContentType);
        (await http.PutAsync(upload.UploadUrl, put)).EnsureSuccessStatusCode();
        return (upload, await agency.Owner.PostAsync($"/api/studio/photos/{upload.Id}/complete", null));
    }

    [Fact]
    public async Task APhoto_ShowsOnTheDraftOnceChecked_AndCanBeRemoved()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var (upload, complete) = await UploadAsync(agency, Jpeg);
        complete.EnsureSuccessStatusCode();
        Assert.Equal("ready", (await complete.Content.ReadFromJsonAsync<PhotoResponse>(JsonDefaults.Options))!.Status);

        var draft = await (await agency.Owner.PostAsJsonAsync("/api/studio/drafts", new { note = "apartment jounieh", photoIds = new[] { upload.Id } }))
            .Content.ReadFromJsonAsync<DraftResponse>(JsonDefaults.Options);
        var photo = Assert.Single(draft!.Photos);
        Assert.Equal("ready", photo.Status);
        using var http = new HttpClient();
        Assert.Equal(Jpeg, await http.GetByteArrayAsync(photo.Url));

        (await agency.Owner.DeleteAsync($"/api/studio/photos/{upload.Id}")).EnsureSuccessStatusCode();
        draft = await agency.Owner.GetFromJsonAsync<DraftResponse>($"/api/studio/drafts/{draft.Id}", JsonDefaults.Options);
        Assert.Empty(draft!.Photos);
    }

    [Fact]
    public async Task AFileThatIsNotTheClaimedPicture_IsRefused_AndSoIsAnUnsupportedType()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var (_, complete) = await UploadAsync(agency, "<html>not a picture</html>"u8.ToArray());
        await complete.AssertProblemAsync(HttpStatusCode.BadRequest, StudioPhotoCodes.Format);

        var gif = await agency.Owner.PostAsJsonAsync("/api/studio/photos", new { contentType = "image/gif", sizeBytes = 10 });
        await gif.AssertValidationErrorAsync("contentType", ValidationCodes.Unsupported);
        var big = await agency.Owner.PostAsJsonAsync("/api/studio/photos", new { contentType = "image/jpeg", sizeBytes = 50L * 1024 * 1024 });
        await big.AssertValidationErrorAsync("sizeBytes", ValidationCodes.TooLarge);
    }

    [Fact]
    public async Task APhotoThatWasNeverConfirmed_CannotBeAttached()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var start = await agency.Owner.PostAsJsonAsync("/api/studio/photos", new { contentType = "image/jpeg", sizeBytes = 100 });
        var upload = (await start.Content.ReadFromJsonAsync<PhotoUploadResponse>(JsonDefaults.Options))!;

        await (await agency.Owner.PostAsync($"/api/studio/photos/{upload.Id}/complete", null)).AssertProblemAsync(HttpStatusCode.Conflict, StudioPhotoCodes.NotUploaded);
        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PostAsJsonAsync("/api/studio/drafts", new { note = "x", photoIds = new[] { upload.Id } })).StatusCode);
    }

    [Fact]
    public async Task AnotherAgency_CannotUseOrRemoveAPhoto()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var other = await _factory.CreateAgencyAsync(Product.Studio);
        var (upload, _) = await UploadAsync(agency, Jpeg);

        await (await other.Owner.PostAsync($"/api/studio/photos/{upload.Id}/complete", null)).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await other.Owner.DeleteAsync($"/api/studio/photos/{upload.Id}")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        Assert.Equal(HttpStatusCode.BadRequest, (await other.Owner.PostAsJsonAsync("/api/studio/drafts", new { note = "x", photoIds = new[] { upload.Id } })).StatusCode);
    }
}
