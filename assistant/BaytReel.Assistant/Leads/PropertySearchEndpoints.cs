using BaytReel.Core.Common;
using BaytReel.Core.Products;
using BaytReel.Core.Search;
using BaytReel.Core.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace BaytReel.Assistant.Leads;

/// <param name="DealType">"sale" or "rent"; either when left out.</param>
public sealed record FindPropertiesRequest(string? DealType, string? Category, string? Area, long? MaxPrice, int? Bedrooms, int? Take);

public sealed record FindPropertiesResponse(IReadOnlyList<PropertyMatch> Matches);

/// <summary>
/// "Find properties" (docs/assistant-plan.md, step 2): what the agency has that fits what a lead asked for. Read-only;
/// the answer comes from the agency's own active listings, never from a model.
/// </summary>
public static class PropertySearchEndpoints
{
    public const int DefaultTake = 3;

    public static IEndpointRouteBuilder MapPropertySearchEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/assistant/search").WithTags("Assistant").RequireAgency().RequireProduct(Product.Assistant);
        group.MapPost("", Find).WithName("AssistantFindProperties");
        return app;
    }

    private static async Task<Results<Ok<FindPropertiesResponse>, ValidationProblem>> Find(
        FindPropertiesRequest request, IPropertySearchService search, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.DealType is { Length: > 0 } dealType && dealType is not ("sale" or "rent"))
        {
            errors["dealType"] = [ValidationCodes.Unsupported];
        }

        if (request.MaxPrice is < 0)
        {
            errors["maxPrice"] = [ValidationCodes.OutOfRange];
        }

        if (request.Bedrooms is < 0 or > 50)
        {
            errors["bedrooms"] = [ValidationCodes.OutOfRange];
        }

        if (request.Take is < 1 or > PropertySearchService.MaxTake)
        {
            errors["take"] = [ValidationCodes.OutOfRange];
        }

        if (request.Category?.Length > 80)
        {
            errors["category"] = [ValidationCodes.TooLong];
        }

        if (request.Area?.Length > 200)
        {
            errors["area"] = [ValidationCodes.TooLong];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var matches = await search.SearchAsync(
            new PropertySearchQuery(request.DealType, request.Category, request.Area, request.MaxPrice, request.Bedrooms, request.Take ?? DefaultTake),
            cancellationToken);
        return TypedResults.Ok(new FindPropertiesResponse(matches));
    }
}
