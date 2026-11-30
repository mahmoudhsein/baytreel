using BaytReel.Core.Common;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;

namespace BaytReel.Api;

/// <summary>
/// Serves the web app's production build (copied into wwwroot at publish) from the API, so the
/// app, the API and the public pages share one origin. In development Vite serves the app instead.
/// </summary>
public static class WebAppHosting
{
    // Only static build output is compressed: compressing responses that mix secrets with
    // user input (API JSON, HTML) over HTTPS can leak them (BREACH).
    private static readonly string[] CompressedTypes =
        ["text/javascript", "application/javascript", "text/css", "image/svg+xml", "application/manifest+json"];

    public static IServiceCollection AddWebAppHosting(this IServiceCollection services) =>
        services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
            options.MimeTypes = CompressedTypes;
        });

    public static WebApplication UseWebAppFiles(this WebApplication app)
    {
        var contentTypes = new FileExtensionContentTypeProvider();
        contentTypes.Mappings[".webmanifest"] = "application/manifest+json";

        app.UseResponseCompression();
        app.UseStaticFiles(new StaticFileOptions
        {
            ContentTypeProvider = contentTypes,
            OnPrepareResponse = context => SetCacheHeaders(context.Context),
        });
        return app;
    }

    /// <summary>
    /// Any other path is a screen of the web app (e.g. /fix/…): answer with index.html and let
    /// the Vue router take over. Unknown /api paths stay a plain 404.
    /// </summary>
    public static WebApplication MapWebAppFallback(this WebApplication app)
    {
        app.Map("/api/{**rest}", () => Problems.NotFound()).ExcludeFromDescription();
        app.MapFallbackToFile("index.html", new StaticFileOptions
        {
            OnPrepareResponse = context => SetCacheHeaders(context.Context),
        });
        return app;
    }

    private static void SetCacheHeaders(HttpContext context)
    {
        // Vite puts content-hashed files under /assets: safe to cache forever. Everything else
        // (index.html and other root files) must be checked on every visit so a new
        // release reaches browsers right away.
        context.Response.Headers[HeaderNames.CacheControl] =
            context.Request.Path.StartsWithSegments("/assets")
                ? "public, max-age=31536000, immutable"
                : "no-cache";
    }
}
