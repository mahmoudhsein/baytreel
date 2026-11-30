using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace BaytReel.Core.Common;

/// <summary>
/// RFC 7807 problem responses carrying an "errorCode" extension the web app uses to pick a
/// translated message.
/// </summary>
public static class Problems
{
    public static ProblemHttpResult WithCode(int statusCode, string errorCode, string title) =>
        TypedResults.Problem(
            statusCode: statusCode,
            title: title,
            extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode });

    /// <summary>404 for anything the caller may not see, including another agency's resource.</summary>
    public static ProblemHttpResult NotFound() =>
        WithCode(StatusCodes.Status404NotFound, ErrorCodes.NotFound, "Not found.");
}

/// <summary>Request-level error codes (problem details "errorCode"); the web app maps them to i18n keys.</summary>
public static class ErrorCodes
{
    public const string NotFound = "not_found";
    public const string Forbidden = "forbidden";
    /// <summary>The endpoint acts for an agency and the request didn't name one (X-Agency-Id).</summary>
    public const string AgencyRequired = "agency_required";
    public const string RateLimited = "rate_limited";
}
