using System.Text.Json;
using BaytReel.Core.Ai;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Listings;
using BaytReel.Core.Tenancy;
using BaytReel.Studio.Data;
using BaytReel.Studio.Drafts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BaytReel.Studio.Social;

public sealed record WritePost(Guid PostId, bool PrepareOnly = false);

/// <summary>
/// Writes a post's captions from its approved draft and the agency's profile (job <c>studio.write_post</c>). When the
/// writer can't answer, the post still opens so staff can write the captions themselves.
/// </summary>
public sealed class WritePostHandler(
    StudioDbContext studio, CoreDbContext core, ITenantContext tenant, IAiService ai, ListingPhotoCopier photoCopier, TimeProvider time, ILogger<WritePostHandler> logger) : IJobHandler<WritePost>
{
    public const string JobType = "studio.write_post";

    public async Task HandleAsync(WritePost payload, JobContext context, CancellationToken cancellationToken)
    {
        var post = await studio.SocialPosts.SingleOrDefaultAsync(p => p.Id == payload.PostId, cancellationToken)
            ?? throw new PermanentJobFailureException("The post doesn't exist.");
        if (post.Status != PostStatus.Writing)
        {
            return;
        }

        if (post.ListingId is { } listingId)
        {
            await photoCopier.EnsureAsync(listingId, cancellationToken);
        }

        if (payload.PrepareOnly)
        {
            post.Status = PostStatus.Ready;
            post.UpdatedAt = time.GetUtcNow();
            await studio.SaveChangesAsync(cancellationToken);
            return;
        }

        var source = await PostSource.LoadAsync(post, studio, core, cancellationToken)
            ?? throw new PermanentJobFailureException("The post's draft or listing doesn't exist.");
        var profile = await core.AgencyProfiles.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var agencyName = await core.Agencies.AsNoTracking().Where(a => a.Id == tenant.AgencyId).Select(a => a.Name).SingleOrDefaultAsync(cancellationToken);

        post.WriterError = null;
        post.WriterDetail = null;
        try
        {
            var result = await ai.RunAsync(
                PostWriterTask.Task,
                new AiRequest
                {
                    Task = "Write the requested formats, in English and Arabic, for this listing.",
                    Data =
                    [
                        new AiData("listing", Facts(source.Facts, source.PricePeriod)),
                        new AiData("agency", Agency(profile, agencyName)),
                        new AiData("formats", JsonSerializer.Serialize(PostFormats.Split(post.Formats))),
                    ],
                    Related = new AiRelated("social_post", post.Id.ToString()),
                },
                cancellationToken);
            var formats = PostFormats.Split(post.Formats);
            var output = result.Output;
            var instagramPost = formats.Contains(PostFormats.InstagramPost);
            post.CaptionEn = instagramPost ? Clean(output.CaptionEn, SocialPostConfiguration.CaptionMaxLength) : null;
            post.CaptionAr = instagramPost ? Clean(output.CaptionAr, SocialPostConfiguration.CaptionMaxLength) : null;
            var story = formats.Contains(PostFormats.InstagramStory);
            post.StoryEn = story ? Clean(output.StoryEn, SocialPostConfiguration.StoryMaxLength) : null;
            post.StoryAr = story ? Clean(output.StoryAr, SocialPostConfiguration.StoryMaxLength) : null;
            var facebook = formats.Contains(PostFormats.FacebookPost);
            post.FacebookEn = facebook ? Clean(output.FacebookEn, SocialPostConfiguration.CaptionMaxLength) : null;
            post.FacebookAr = facebook ? Clean(output.FacebookAr, SocialPostConfiguration.CaptionMaxLength) : null;
        }
        catch (AiBudgetExceededException)
        {
            post.WriterError = "budget_exceeded";
            logger.LogWarning("Post {PostId} was not written: the agency's AI budget is used up", post.Id);
        }
        catch (AiUnavailableException e)
        {
            post.WriterError = e.Code;
            post.WriterDetail = e.Detail is { Length: > 500 } detail ? detail[..500] : e.Detail;
            logger.LogWarning(e, "Post {PostId} was not written: the model call failed with {Code}", post.Id, e.Code);
        }
        catch (Exception e) when (e is not OperationCanceledException && context.Attempt >= context.MaxAttempts)
        {
            post.WriterError = "unexpected";
            logger.LogError(e, "Post {PostId} was not written: unexpected failure on the last attempt", post.Id);
        }

        post.Status = PostStatus.Ready;
        post.UpdatedAt = time.GetUtcNow();
        await studio.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The confirmed facts of the listing, as JSON the model reads as data.</summary>
    internal static string Facts(Draft draft, PricePeriod? pricePeriod = null) => JsonSerializer.Serialize(new
    {
        title = draft.Title,
        dealType = draft.DealType,
        category = draft.Category,
        location = draft.Location,
        priceUsd = draft.PriceAmount,
        pricePeriod = pricePeriod,
        attributes = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(draft.AttributesJson, JsonDefaults.Options) ?? [],
        description = draft.DescriptionEn,
    }, JsonDefaults.Options);

    /// <summary>The agency's name and public contact details; nothing else from the profile.</summary>
    internal static string Agency(BaytReel.Core.Features.Agencies.AgencyProfile? profile, string? fallbackName) => JsonSerializer.Serialize(new
    {
        nameEn = profile?.DisplayNameEn ?? fallbackName,
        nameAr = profile?.DisplayNameAr,
        phones = profile?.OfficePhones ?? [],
        whatsapp = profile?.WhatsAppNumber,
        website = profile?.Website,
    }, JsonDefaults.Options);

    private static string? Clean(string? value, int maxLength)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length > maxLength ? text[..maxLength] : text;
    }
}
