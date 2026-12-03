# Worker image: job queue, scheduler and sync.
# Build from the repo root: docker build -f deploy/docker/worker.Dockerfile -t baytreel-worker .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY nuget.config Directory.Build.props BaytReel.slnx ./
COPY core/ core/
COPY fix/ fix/
RUN dotnet publish core/BaytReel.Worker -c Release -o /out

# aspnet, not runtime: Core references the ASP.NET Core shared framework (endpoints, options,
# health checks), so the worker needs it even though it serves no HTTP.
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out ./
USER $APP_UID
ENTRYPOINT ["dotnet", "BaytReel.Worker.dll"]
