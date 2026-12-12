# API image: ASP.NET Core API with the web app build in wwwroot.
# Build from the repo root: docker build -f deploy/docker/api.Dockerfile -t baytreel-api .
FROM node:24-alpine AS web
WORKDIR /src/web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build-only

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY nuget.config Directory.Build.props BaytReel.slnx ./
COPY core/ core/
COPY fix/ fix/
COPY studio/ studio/
COPY assistant/ assistant/
RUN dotnet publish core/BaytReel.Api -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out ./
COPY --from=web /src/web/dist ./wwwroot
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "BaytReel.Api.dll"]
