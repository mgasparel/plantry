# syntax=docker/dockerfile:1
# Multi-stage Dockerfile for Plantry.Web (ADR-016 Decision 1)
# Build: docker build -t <image-ref> .
# Run:   docker run -p 8080:8080 \
#           -e ConnectionStrings__plantrydb="Host=...;Database=plantrydb;Username=postgres;Password=..." \
#           -e Database__AppUserPassword="..." \
#           <image-ref>

# ── Stage 0: frontend SPA build (ADR-025) ────────────────────────────────────
# Builds the React + TypeScript + Vite SPA into static assets; Node never enters
# the final ASP.NET runtime image.
FROM node:22-alpine AS frontend
WORKDIR /client
COPY src/Plantry.Web.Client/package.json src/Plantry.Web.Client/package-lock.json ./
RUN npm ci
COPY src/Plantry.Web.Client/ ./
RUN npm run build -- --outDir /client/dist

# ── Stage 1: restore ─────────────────────────────────────────────────────────
# Pinned by digest to SDK 10.0.300 (matches global.json's rollForward:latestPatch
# band) — the floating `:10.0` tag drifted to SDK 10.0.401, a different feature
# band, which broke `dotnet restore` in the container. Update global.json and this
# digest together when intentionally moving to a new SDK feature band.
FROM mcr.microsoft.com/dotnet/sdk@sha256:c0790639332692a0d56cdd81ed581cfd24d040d9839764c138994866df89a3b6 AS restore
WORKDIR /src

# Copy global.json and every .csproj (structure preserved via COPY --parents) so the
# restore layer is cached independently of source changes. The wildcard auto-discovers
# new projects — do NOT hand-list csprojs here (that list silently drifts when a bounded
# context is added, breaking the build; see plantry-vrht). We restore the Web project
# directly (not solution-level), so test projects are not needed here and test edits do
# not bust the restore-layer cache.
COPY global.json ./
COPY --parents src/**/*.csproj ./

RUN dotnet restore src/Plantry.Web/Plantry.Web.csproj

# ── Stage 2: build & publish ─────────────────────────────────────────────────
FROM restore AS publish
WORKDIR /src

# Copy full source (restore cache already warm) and built SPA assets
COPY src/ src/
COPY --from=frontend /client/dist src/Plantry.Web/wwwroot/app

RUN dotnet publish src/Plantry.Web/Plantry.Web.csproj \
    --no-restore \
    --configuration Release \
    --output /app/publish

# ── Stage 3: runtime ──────────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Kestrel listens on 8080 inside the container (standard non-root port for containers).
# The host-level port mapping is the operator's responsibility (-p 80:8080 or via Compose).
ENV ASPNETCORE_URLS=http://+:8080
ENV ASPNETCORE_ENVIRONMENT=Production
ENV DOTNET_RUNNING_IN_CONTAINER=true

EXPOSE 8080

COPY --from=publish /app/publish .

# Connection string and app_user password are injected at runtime — never baked into the image.
# Required at startup:
#   ConnectionStrings__plantrydb  — full Postgres owner connection string
#   Database__AppUserPassword     — password for the least-privilege app_user role
ENTRYPOINT ["dotnet", "Plantry.Web.dll"]
