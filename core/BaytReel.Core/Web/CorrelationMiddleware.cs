using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BaytReel.Core.Web;

/// <summary>
/// Gives every request a correlation id (architecture §9, "Logging": correlation ids instead of
/// personal data). A well-formed incoming <c>X-Correlation-Id</c> is kept; otherwise the trace id is
/// used. It is returned in the response header and added to every log line of the request.
/// </summary>
public static class CorrelationMiddleware
{
    public const string Header = "X-Correlation-Id";

    public static IApplicationBuilder UseCorrelationId(this IApplicationBuilder app) =>
        app.Use(async (http, next) =>
        {
            var incoming = http.Request.Headers[Header].ToString();
            var id = IsWellFormed(incoming) ? incoming : Activity.Current?.TraceId.ToString() ?? http.TraceIdentifier;
            http.TraceIdentifier = id;
            http.Response.Headers[Header] = id;

            var logger = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("BaytReel.Request");
            using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = id }))
            {
                await next(http);
            }
        });

    /// <summary>Only short ids of letters, digits and dashes: a header is untrusted and ends up in logs.</summary>
    internal static bool IsWellFormed(string value) =>
        value.Length is > 0 and <= 64 && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
}
