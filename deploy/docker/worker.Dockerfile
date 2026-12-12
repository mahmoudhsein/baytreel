# Worker image: job queue, scheduler and sync, with a headless Chromium for website syncs of sites
# that only show their listings after JavaScript runs (BrowserPageRenderer).
# Build from the repo root: docker build -f deploy/docker/worker.Dockerfile -t baytreel-worker .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY nuget.config Directory.Build.props BaytReel.slnx ./
COPY core/ core/
COPY fix/ fix/
COPY studio/ studio/
COPY assistant/ assistant/
RUN dotnet publish core/BaytReel.Worker -c Release -r linux-x64 --self-contained false -o /out

# aspnet, not runtime: Core references the ASP.NET Core shared framework (endpoints, options,
# health checks), so the worker needs it even though it serves no HTTP.
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out ./
# Chromium (headless shell) and its system libraries, installed by the Playwright driver that ships
# with the app, so the browser always matches the Microsoft.Playwright package version.
ENV PLAYWRIGHT_BROWSERS_PATH=/ms-playwright
# The package index in the base image goes stale when Ubuntu replaces a security update (a 404 on a .deb), so it
# is refreshed first and the install is tried a second time.
RUN install_browser() { /app/.playwright/node/linux-x64/node /app/.playwright/package/cli.js install --with-deps --only-shell chromium; } \
    && apt-get update \
    && (install_browser || (apt-get update && install_browser)) \
    && rm -rf /var/lib/apt/lists/* \
    && chmod -R a+rX /ms-playwright \
    && chmod -R a+rX /app/.playwright
# dotnet publish keeps the driver's node as rwxr--r-- (root only). Docker's default capabilities hid
# that; Azure runs without them, so the app user couldn't start it. a+rX above makes it executable.
USER $APP_UID
ENTRYPOINT ["dotnet", "BaytReel.Worker.dll"]
