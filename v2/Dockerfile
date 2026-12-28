# The box: one native file, its pages, and nothing else. docker build -t shopper-box .
FROM oven/bun:1 AS web
WORKDIR /src/Shopper.Web
COPY src/Shopper.Web/package.json src/Shopper.Web/bun.lock ./
RUN bun install --frozen-lockfile
COPY src/Shopper.Web/ ./
RUN bun run build

FROM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
RUN apt-get update && apt-get install -y --no-install-recommends clang zlib1g-dev
WORKDIR /v2
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
COPY --from=web /src/Shopper.Api/wwwroot/build/ src/Shopper.Api/wwwroot/build/
RUN --mount=type=cache,target=/root/.nuget/packages \
    dotnet publish src/Shopper.Api -c Release -o /out -p:DebugType=None -p:StripSymbols=true \
    && rm -f /out/*.dbg && mkdir /keys

# No shell, no package manager, no .NET runtime.
FROM mcr.microsoft.com/dotnet/runtime-deps:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /out ./
COPY --from=build --chown=$APP_UID /keys /keys
# Npgsql asks for Kerberos first unless told not to, and it is not here.
ENV ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_HTTP_PORTS=8080 SHOPPER_KEYS=/keys PGGSSENCMODE=disable
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["./shopper"]
