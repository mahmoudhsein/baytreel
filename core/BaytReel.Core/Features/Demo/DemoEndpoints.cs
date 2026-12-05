using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Demo;

/// <summary>
/// Placeholder photos for the demo listings: <c>/demo-photos/{scene}-{listing}.svg</c> answers the scene's
/// drawing, so every listing has photos of its own name (shared names would look like a template cover photo).
/// Only while the demo is on.
/// </summary>
public static partial class DemoEndpoints
{
    public static IEndpointRouteBuilder MapDemoEndpoints(this IEndpointRouteBuilder app)
    {
        if (!app.ServiceProvider.GetRequiredService<IOptions<DemoOptions>>().Value.Enabled)
        {
            return app;
        }

        app.MapGet("/demo-photos/{file}", (string file, HttpContext http) =>
            {
                var match = PhotoName().Match(file);
                var stream = match.Success
                    ? typeof(DemoEndpoints).Assembly.GetManifestResourceStream($"BaytReel.Demo.Photos.{match.Groups["scene"].Value}.svg")
                    : null;
                if (stream is null)
                {
                    return Results.NotFound();
                }

                http.Response.Headers.CacheControl = "public, max-age=86400";
                return Results.Stream(stream, "image/svg+xml");
            })
            .ExcludeFromDescription()
            .WithName("DemoPhoto");
        return app;
    }

    [GeneratedRegex("^(?<scene>[a-z]+(?:-soon)?)(?:-[a-z0-9-]+)?\\.svg$")]
    private static partial Regex PhotoName();
}
