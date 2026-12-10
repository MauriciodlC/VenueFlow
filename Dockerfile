# Staging images, built from the repository root:
#   docker build --target api -t venueflow-api .
#   docker build --target web -t venueflow-web .
# The api image also runs the pre-deploy migration (`migrate`) and the
# background worker (`worker`); see docs/ops/staging.md.

# --- API --------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS api-build
WORKDIR /src
COPY global.json .editorconfig ./
COPY services/api/Directory.Build.props services/api/
COPY services/api/src/VenueFlow.Domain/VenueFlow.Domain.csproj services/api/src/VenueFlow.Domain/
COPY services/api/src/VenueFlow.Infrastructure/VenueFlow.Infrastructure.csproj services/api/src/VenueFlow.Infrastructure/
COPY services/api/src/VenueFlow.Api/VenueFlow.Api.csproj services/api/src/VenueFlow.Api/
RUN dotnet restore services/api/src/VenueFlow.Api/VenueFlow.Api.csproj
COPY services/api/src services/api/src
RUN dotnet publish services/api/src/VenueFlow.Api/VenueFlow.Api.csproj \
      --configuration Release --no-restore --output /app

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS api
WORKDIR /app
COPY --from=api-build /app ./
# Staging by default: the API refuses placeholder secrets, unencrypted database
# connections and a missing proxy setting outside Development.
ENV ASPNETCORE_ENVIRONMENT=Staging \
    ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_NOLOGO=1
EXPOSE 8080
# Non-root user shipped with the .NET images.
USER $APP_UID
ENTRYPOINT ["dotnet", "VenueFlow.Api.dll"]

# --- Web --------------------------------------------------------------------
FROM node:22-slim AS web-build
WORKDIR /repo
RUN npm install --global pnpm@10.4.1
COPY package.json pnpm-workspace.yaml ./
COPY apps/web/package.json apps/web/
# No lockfile is committed yet (same as CI); switch to --frozen-lockfile once it is.
RUN pnpm install --no-frozen-lockfile --filter @venueflow/web
COPY apps/web apps/web
RUN pnpm --filter @venueflow/web build

# The built Vue app behind nginx, which also forwards /api/ to the API on the
# private network, so the browser sees one origin (the session cookie is
# SameSite=Strict and the API is never exposed directly).
FROM nginxinc/nginx-unprivileged:1.27-alpine AS web
# Rendered by the image's entrypoint (envsubst) from PORT and API_URL.
COPY apps/web/deploy/default.conf.template /etc/nginx/templates/default.conf.template
COPY --from=web-build /repo/apps/web/dist /usr/share/nginx/html
ENV PORT=8080
EXPOSE 8080
